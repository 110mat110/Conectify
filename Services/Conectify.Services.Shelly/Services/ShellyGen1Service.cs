using Conectify.Database;
using Conectify.Services.Shelly.Models.Gen1;
using Conectify.Services.Shelly.Models.Shelly;
using Microsoft.EntityFrameworkCore;
using Newtonsoft.Json;
using System.Collections.Concurrent;

namespace Conectify.Services.Shelly.Services;

/// <summary>What became of adding a Gen1 device on the dashboard.</summary>
public sealed record Gen1AddResult(bool Success, string Message);

/// <summary>
/// Gen1 devices cannot dial in the way Gen2+ do, so they are polled: GET /status every <see cref="PollInterval"/>,
/// turned into the events a Gen2 status gives (<see cref="IShellyService.ReportPolledStatus"/>). A poll is a snapshot
/// - its state reaches the server only when it differs from what was reported last, so a restart of the service or of
/// the device sets off no rules. Each device has a loop of its own, so one that does not answer holds up no other.
/// Devices are added on the dashboard by address and stored with the other Shellys, and polled again after a restart.
/// </summary>
public class ShellyGen1Service(IServiceScopeFactory scopeFactory, WebsocketCache cache, ILogger<ShellyGen1Service> logger) : BackgroundService
{
    public static readonly TimeSpan PollInterval = TimeSpan.FromSeconds(5);

    /// <summary>A device that does not answer is off or away - asking it every few seconds changes nothing.</summary>
    public static readonly TimeSpan OfflinePollInterval = TimeSpan.FromSeconds(30);

    private static readonly TimeSpan FirstRetry = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan MaxRetry = TimeSpan.FromMinutes(1);

    private readonly ConcurrentDictionary<string, DevicePoll> polls = new();
    private readonly CancellationTokenSource shutdown = new();

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var stop = stoppingToken.Register(shutdown.Cancel);
        try
        {
            foreach (var device in await LoadStoredDevices(shutdown.Token))
            {
                // Registered with the server by its loop - the server may not be up yet either.
                Track(device, registered: false);
            }
        }
        catch (OperationCanceledException) when (shutdown.IsCancellationRequested)
        {
            // the service is stopping
        }
    }

    /// <summary>Ends the device loops too - those of devices added on the dashboard run whether this has started or not.</summary>
    public override async Task StopAsync(CancellationToken cancellationToken)
    {
        shutdown.Cancel();
        await base.StopAsync(cancellationToken);
        await Task.WhenAll(polls.Values.Select(x => x.Loop)).WaitAsync(cancellationToken);
    }

    /// <summary>
    /// Finds out what answers at the address and starts polling it. Refuses what it cannot poll - a Gen2+ device, a
    /// model without a mapping, a device with restricted login - and says why, for the dashboard to show.
    /// </summary>
    public async Task<Gen1AddResult> Add(string input, CancellationToken ct = default)
    {
        var address = ShellyGen1Client.NormalizeAddress(input);
        if (address is null)
        {
            return new(false, $"\"{input}\" is not an IP address or host name.");
        }

        using var scope = scopeFactory.CreateScope();
        var client = scope.ServiceProvider.GetRequiredService<ShellyGen1Client>();

        Gen1DeviceInfo info;
        Gen1Settings settings;
        try
        {
            info = await client.GetDeviceInfo(address, ct);
            if (Refuse(address, info) is string refusal)
            {
                return new(false, refusal);
            }

            settings = await client.GetSettings(address, ct);
        }
        catch (Exception ex) when (IsDeviceFailure(ex, ct))
        {
            return new(false, $"No Gen1 Shelly answers at {address}: {Describe(ex)}.");
        }

        // The hostname is fixed (made from the MAC), so the device keeps its id - and its sensors - when its address changes.
        var id = settings.Device?.Hostname ?? $"{info.Type}-{info.Mac}".ToLowerInvariant();
        var name = string.IsNullOrWhiteSpace(settings.Name) ? id : settings.Name;

        ShellyGen1? shelly;
        try
        {
            shelly = await scope.ServiceProvider.GetRequiredService<ShellyFactory>().GetShelly(info.Type!, id, name, address) as ShellyGen1;
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Gen1 shelly {id} at {address} could not be registered", id, address);
            return new(false, $"{name} at {address} answers, but could not be registered: {ex.Message}");
        }

        if (shelly is null)
        {
            return new(false, $"{name} at {address} could not be set up.");
        }

        Track(shelly, registered: true);
        logger.LogInformation("Gen1 shelly {id} ({model}) added at {address}", id, info.Type, address);
        return new(true, $"{shelly.Name} ({info.Type}) at {address} added.");
    }

    /// <summary>
    /// Switches a relay, then polls the device at once. The new state reaches the server through that poll, in order
    /// with all the others - reported from here, a poll already on its way could follow it with the old state.
    /// </summary>
    public async Task SwitchRelay(ShellyDeviceCacheItem device, int channel, bool on, CancellationToken ct = default)
    {
        if (device.Shelly is not ShellyGen1 shelly)
        {
            return;
        }

        try
        {
            using var scope = scopeFactory.CreateScope();
            var relay = await scope.ServiceProvider.GetRequiredService<ShellyGen1Client>().SetRelay(shelly.Address, channel, on, ct);
            logger.LogInformation("SENT TO GEN1 SHELLY {id}: relay/{channel} turn={turn}, it is {state} now", device.ShellyId, channel,
                on ? "on" : "off", relay.IsOn switch { true => "on", false => "off", null => "unknown" });
        }
        catch (Exception ex) when (IsDeviceFailure(ex, ct))
        {
            logger.LogWarning("Cannot switch gen1 shelly {id} at {address}: {reason}", device.ShellyId, shelly.Address, Describe(ex));
        }

        if (polls.TryGetValue(device.ShellyId, out var poll))
        {
            poll.Wake();
        }
    }

    /// <summary>
    /// Polls every Gen1 device now - what their action URLs call when a relay or the button changes. All of them: the
    /// call cannot be told apart by where it comes from, which behind Docker's NAT may be the gateway.
    /// </summary>
    public void PollAllNow()
    {
        foreach (var poll in polls.Values)
        {
            poll.Wake();
        }
    }

    private static string? Refuse(string address, Gen1DeviceInfo info)
    {
        if (info.Gen >= 2)
        {
            return $"{address} is a Gen{info.Gen} Shelly. Those connect by themselves: point its outbound websocket at /ws of this service.";
        }

        if (string.IsNullOrEmpty(info.Type))
        {
            return $"{address} does not answer like a Shelly.";
        }

        if (!ShellyFactory.IsGen1Model(info.Type))
        {
            return $"{address} is a {info.Type}, which this service has no mapping for.";
        }

        if (info.Auth)
        {
            return $"{address} has restricted login enabled. Turn it off in the device's web UI, the service cannot sign in.";
        }

        return null;
    }

    private void Track(ShellyGen1 shelly, bool registered)
    {
        var device = cache.Cache.AddOrUpdate(shelly.Id,
            _ => new ShellyDeviceCacheItem { ShellyId = shelly.Id, Shelly = shelly },
            (_, existing) =>
            {
                existing.Shelly = shelly;
                return existing;
            });
        device.Model = shelly.Model;

        // Until the first answer, which brings the address the device itself reports.
        device.IpAddress = shelly.Address;

        var poll = polls.GetOrAdd(shelly.Id, _ => new DevicePoll(shelly));
        lock (poll)
        {
            // Added again at another address: the loop that runs goes on, at the new one - from now on.
            poll.Device = shelly;
            poll.Registered |= registered;
            if (poll.Started)
            {
                poll.Wake();
                return;
            }

            poll.Started = true;
            poll.Loop = Run(poll, device, shutdown.Token);
        }
    }

    private async Task Run(DevicePoll poll, ShellyDeviceCacheItem device, CancellationToken ct)
    {
        // Out of the caller's lock before the first request.
        await Task.Yield();

        var registerRetry = FirstRetry;
        var nextRegister = DateTimeOffset.MinValue;

        while (true)
        {
            var answered = false;
            try
            {
                if (!poll.Registered && DateTimeOffset.Now >= nextRegister)
                {
                    if (!await TryRegister(poll, device))
                    {
                        nextRegister = DateTimeOffset.Now + registerRetry;
                        registerRetry = registerRetry * 2 > MaxRetry ? MaxRetry : registerRetry * 2;
                    }
                }

                answered = await Poll(poll.Device, device, ct);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                return;
            }
            catch (Exception ex)
            {
                // Nothing may end the loop - the device would not be polled again until the service restarts.
                logger.LogError(ex, "Polling gen1 shelly {id} failed", device.ShellyId);
            }

            try
            {
                await poll.WaitForNext(answered ? PollInterval : OfflinePollInterval, ct);
            }
            catch (OperationCanceledException)
            {
                return;
            }
        }
    }

    /// <summary>
    /// Registers the sensors and actuators of a stored device with the server again, as those of a Gen2+ device are on
    /// each connect. Polling goes on meanwhile - the dashboard shows the device either way.
    /// </summary>
    private async Task<bool> TryRegister(DevicePoll poll, ShellyDeviceCacheItem device)
    {
        var stored = poll.Device;
        try
        {
            using var scope = scopeFactory.CreateScope();
            var factory = scope.ServiceProvider.GetRequiredService<ShellyFactory>();
            if (await factory.GetShelly(stored.Model, stored.Id, stored.Name, stored.Address) is not ShellyGen1 shelly)
            {
                return false;
            }

            lock (poll)
            {
                // Unless it has been added again meanwhile - that registered it already, maybe at another address.
                if (ReferenceEquals(poll.Device, stored))
                {
                    poll.Device = shelly;
                    device.Shelly = shelly;
                }

                poll.Registered = true;
            }

            return true;
        }
        catch (Exception ex)
        {
            logger.LogWarning("Could not register gen1 shelly {id} with the server, retrying later: {message}", device.ShellyId, ex.Message);
            return false;
        }
    }

    /// <returns>Whether the device answered.</returns>
    private async Task<bool> Poll(ShellyGen1 shelly, ShellyDeviceCacheItem device, CancellationToken ct)
    {
        using var scope = scopeFactory.CreateScope();

        Gen1Status status;
        try
        {
            status = await scope.ServiceProvider.GetRequiredService<ShellyGen1Client>().GetStatus(shelly.Address, ct);
        }
        catch (Exception ex) when (IsDeviceFailure(ex, ct))
        {
            var reason = Describe(ex);

            // Once when it stops answering, not on every poll after.
            if (device.Reachable || device.PollError is null)
            {
                logger.LogWarning("Gen1 shelly {id} at {address} does not answer: {reason}", device.ShellyId, shelly.Address, reason);
            }

            device.Reachable = false;
            device.PollError = reason;
            return false;
        }

        if (!device.Reachable)
        {
            logger.LogInformation("Gen1 shelly {id} at {address} answers", device.ShellyId, shelly.Address);
        }

        device.Reachable = true;
        device.PollError = null;
        device.Firmware = status.Update?.OldVersion ?? device.Firmware;

        await scope.ServiceProvider.GetRequiredService<IShellyService>().ReportPolledStatus(device, status.ToParams());
        return true;
    }

    private async Task<List<ShellyGen1>> LoadStoredDevices(CancellationToken ct)
    {
        var retry = FirstRetry;
        while (true)
        {
            try
            {
                using var scope = scopeFactory.CreateScope();
                var rows = await scope.ServiceProvider.GetRequiredService<ConectifyDb>().Shellys.AsNoTracking().ToListAsync(ct);
                var devices = rows.Select(ShellyFactory.ReadGen1).OfType<ShellyGen1>().ToList();
                logger.LogInformation("Polling {count} stored gen1 shellys", devices.Count);
                return devices;
            }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            {
                // Right after a restart of the whole system the database may not be up yet.
                logger.LogWarning("Could not load the gen1 shellys from the database, retrying in {retry}: {message}", retry, ex.Message);
                await Task.Delay(retry, ct);
                retry = retry * 2 > MaxRetry ? MaxRetry : retry * 2;
            }
        }
    }

    /// <summary>The device did not answer, or not with what was asked for - as opposed to the service stopping.</summary>
    private static bool IsDeviceFailure(Exception ex, CancellationToken ct) =>
        !ct.IsCancellationRequested && ex is HttpRequestException or TaskCanceledException or JsonException;

    private static string Describe(Exception ex) => ex switch
    {
        TaskCanceledException => $"no answer within {ShellyGen1Client.RequestTimeout.TotalSeconds:0} s",
        JsonException => "the answer is not what a Gen1 Shelly sends",
        _ => ex.Message,
    };

    private sealed class DevicePoll(ShellyGen1 device)
    {
        private readonly SemaphoreSlim wake = new(0, 1);

        public ShellyGen1 Device { get; set; } = device;
        public bool Registered { get; set; }
        public bool Started { get; set; }
        public Task Loop { get; set; } = Task.CompletedTask;

        /// <summary>Cuts the wait for the next poll short.</summary>
        public void Wake()
        {
            lock (wake)
            {
                if (wake.CurrentCount == 0)
                {
                    wake.Release();
                }
            }
        }

        public Task WaitForNext(TimeSpan interval, CancellationToken ct) => wake.WaitAsync(interval, ct);
    }
}
