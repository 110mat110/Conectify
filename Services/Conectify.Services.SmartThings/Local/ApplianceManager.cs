using Conectify.Services.SmartThings.Models;

namespace Conectify.Services.SmartThings.Local;

/// <summary>The air conditioners on the LAN: the list the user keeps in the UI, and a live connection to each.</summary>
public interface IApplianceManager
{
    /// <summary>Raised whenever a unit's state changes, on that unit's worker thread. Handlers must return quickly.</summary>
    event Action<AirConditionerState>? StateChanged;

    /// <summary>Every configured unit and how the connection to it is doing.</summary>
    IReadOnlyList<ApplianceStatus> List();

    /// <summary>The last known state of every unit that has reported one.</summary>
    IReadOnlyList<AirConditionerState> States();

    /// <summary>Adds a unit by its IPv4 address and starts talking to it; an address already on the list is renamed.</summary>
    /// <exception cref="ArgumentException">Not an IPv4 address.</exception>
    ApplianceStatus Add(string ip, string? name);

    /// <summary>Removes a unit and closes its session. Its Conectify device stays.</summary>
    bool Remove(string id);

    /// <summary>Sends a command to the unit with this OCF device id and waits for its answer.</summary>
    /// <returns>True when the unit accepted it.</returns>
    Task<bool> SendCommandAsync(Guid deviceId, string capability, string payload, CancellationToken ct);
}

/// <summary>
/// Starts a <see cref="ApplianceWorker"/> per stored unit when the host starts, and one more for each
/// unit added later; stops them all when the host stops.
/// </summary>
public sealed class ApplianceManager(SmartThingsConfiguration configuration, ILoggerFactory loggerFactory) : IApplianceManager, IHostedService
{
    private static readonly TimeSpan StopWait = TimeSpan.FromSeconds(5);

    private readonly ILogger<ApplianceManager> logger = loggerFactory.CreateLogger<ApplianceManager>();
    private readonly Lock gate = new();
    private readonly Dictionary<string, ApplianceWorker> workers = [];
    private ApplianceStore? store;

    public event Action<AirConditionerState>? StateChanged;

    private ApplianceStore Store => store ?? throw new InvalidOperationException("The appliance manager has not started.");

    public Task StartAsync(CancellationToken cancellationToken)
    {
        store = new ApplianceStore(configuration.AppliancesFile, logger);
        var appliances = store.All();
        logger.LogInformation("Starting {Count} air conditioner connection(s) from {Path}", appliances.Count, configuration.AppliancesFile);
        lock (gate)
        {
            foreach (var appliance in appliances)
            {
                StartWorker(appliance);
            }
        }
        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken)
    {
        List<ApplianceWorker> running;
        lock (gate)
        {
            running = [.. workers.Values];
            workers.Clear();
        }

        foreach (var worker in running)
        {
            worker.Stop();
        }
        // Each worker deregisters its observations before closing; a unit that does not answer is not waited for.
        var deadline = DateTime.UtcNow + StopWait;
        foreach (var worker in running)
        {
            var left = deadline - DateTime.UtcNow;
            worker.Join(left > TimeSpan.Zero ? left : TimeSpan.Zero);
        }
        return Task.CompletedTask;
    }

    public IReadOnlyList<ApplianceStatus> List()
    {
        lock (gate)
        {
            return workers.Values.Select(x => x.Status).ToList();
        }
    }

    public IReadOnlyList<AirConditionerState> States()
    {
        lock (gate)
        {
            return workers.Values.Select(x => x.State).OfType<AirConditionerState>().ToList();
        }
    }

    public ApplianceStatus Add(string ip, string? name)
    {
        lock (gate)
        {
            var appliance = Store.Add(ip, name);
            if (workers.TryGetValue(appliance.Id, out var existing))
            {
                existing.Rename(appliance.Name);
                return existing.Status;
            }
            return StartWorker(appliance).Status;
        }
    }

    public bool Remove(string id)
    {
        ApplianceWorker? worker;
        lock (gate)
        {
            if (!Store.Remove(id))
            {
                return false;
            }
            if (workers.Remove(id, out worker))
            {
                worker.StateChanged -= OnStateChanged;
            }
        }
        worker?.Stop();
        return true;
    }

    public Task<bool> SendCommandAsync(Guid deviceId, string capability, string payload, CancellationToken ct)
    {
        ApplianceWorker? worker;
        lock (gate)
        {
            worker = workers.Values.FirstOrDefault(x => Guid.TryParse(x.Status.Di, out var di) && di == deviceId);
        }
        return worker is null ? Task.FromResult(false) : worker.SendCommandAsync(capability, payload, ct);
    }

    private ApplianceWorker StartWorker(StoredAppliance appliance)
    {
        var worker = new ApplianceWorker(
            appliance,
            () => ClientCredentials.Load(configuration.CertificatePath, configuration.KeyPath),
            TimeSpan.FromSeconds(Math.Max(5, configuration.PollIntervalSeconds)),
            loggerFactory.CreateLogger<ApplianceWorker>());
        worker.StateChanged += OnStateChanged;
        workers[appliance.Id] = worker;
        worker.Start();
        return worker;
    }

    private void OnStateChanged(AirConditionerState state) => StateChanged?.Invoke(state);
}
