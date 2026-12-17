using System.Threading.Channels;
using Conectify.Services.SmartThings.Local;
using Conectify.Services.SmartThings.Models;

namespace Conectify.Services.SmartThings.Services;

/// <summary>
/// Keeps Conectify up to date: a unit's values go out as soon as it reports a change (OBSERVE or a
/// poll), a unit seen for the first time is registered first, and once a minute every unit is
/// registered again and every value re-sent. One loop does all of it, so two registrations of the
/// same unit never race to create its capability rows.
/// </summary>
public sealed class AirConditionerSync(IApplianceManager appliances, IServiceScopeFactory scopeFactory, ILogger<AirConditionerSync> logger) : BackgroundService
{
    private static readonly TimeSpan FullSyncInterval = TimeSpan.FromMinutes(1);

    // A state to push, or null for a full sync.
    private readonly Channel<AirConditionerState?> work = Channel.CreateUnbounded<AirConditionerState?>(new() { SingleReader = true });
    private readonly HashSet<string> registered = [];

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        appliances.StateChanged += OnStateChanged;
        try
        {
            var ticker = Tick(stoppingToken);
            await foreach (var item in work.Reader.ReadAllAsync(stoppingToken))
            {
                await using var scope = scopeFactory.CreateAsyncScope();
                var service = scope.ServiceProvider.GetRequiredService<SmartThingsService>();
                try
                {
                    if (item is null)
                    {
                        await FullSync(service, stoppingToken);
                    }
                    else
                    {
                        await Push(service, item, stoppingToken);
                    }
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    logger.LogError(ex, "Updating Conectify with the air conditioners failed");
                }
            }
            await ticker;
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
        }
        finally
        {
            appliances.StateChanged -= OnStateChanged;
        }
    }

    private async Task Tick(CancellationToken ct)
    {
        using var timer = new PeriodicTimer(FullSyncInterval);
        do
        {
            work.Writer.TryWrite(null);
        }
        while (await timer.WaitForNextTickAsync(ct));
    }

    private async Task FullSync(SmartThingsService service, CancellationToken ct)
    {
        // Registration first, so a unit added since the last tick gets its sensors and actuators; a
        // failure there must not stop the values of the units that are registered already.
        try
        {
            foreach (var state in appliances.States())
            {
                await service.RegisterDevice(state, ct);
                registered.Add(state.Di);
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "Registering the air conditioners failed");
        }

        await service.RefreshAllCapabilities(ct);
    }

    private async Task Push(SmartThingsService service, AirConditionerState state, CancellationToken ct)
    {
        if (!state.Online)
        {
            return;
        }
        if (!registered.Contains(state.Di))
        {
            await service.RegisterDevice(state, ct);
            registered.Add(state.Di);
        }
        await service.ReportState(state, ct);
    }

    // On a worker thread: hand over and return.
    private void OnStateChanged(AirConditionerState state) => work.Writer.TryWrite(state);
}
