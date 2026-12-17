using System.Collections.Concurrent;
using System.Formats.Cbor;
using System.Net;
using System.Security.Cryptography;
using System.Text.Json.Nodes;
using Conectify.Services.SmartThings.Models;

namespace Conectify.Services.SmartThings.Local;

/// <summary>
/// Keeps one air conditioner connected, on a thread of its own (the DTLS stack is blocking): finds
/// its secure port, opens the DTLS session, reads its device id, registers OBSERVE on its resources,
/// polls them as a fallback (the unit only pushes while its cloud link is up), pings to keep the
/// session alive, sends commands, and reconnects with a growing pause when anything breaks.
/// </summary>
public sealed class ApplianceWorker
{
    public const string StatusOnline = "online";

    private const int PingIntervalMs = 20_000;
    // Pings draw an RST every 20 s, so this much silence means the session is gone.
    private const int SilenceLimitMs = 65_000;
    // A read too soon after a write can make the unit revert it.
    private const int RereadDelayMs = 2_000;
    private const int ReceiveSliceMs = 250;
    private static readonly TimeSpan ReconnectMin = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan ReconnectMax = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan CommandTimeout = TimeSpan.FromSeconds(30);

    private readonly Func<ClientCredentials> credentials;
    private readonly TimeSpan pollInterval;
    private readonly ILogger logger;
    private readonly Thread thread;
    private readonly CancellationTokenSource stop = new();
    private readonly ConcurrentQueue<PendingCommand> commands = new();
    private readonly Lock gate = new();

    // Worker thread only.
    private readonly Dictionary<string, JsonNode?> resources = [];

    // Shared, under gate.
    private StoredAppliance appliance;
    private string? deviceName;
    private string? di;
    private int? port;
    private string status = "starting";
    private AirConditionerState? state;

    public ApplianceWorker(StoredAppliance appliance, Func<ClientCredentials> credentials, TimeSpan pollInterval, ILogger logger)
    {
        this.appliance = appliance;
        this.credentials = credentials;
        this.pollInterval = pollInterval;
        this.logger = logger;
        thread = new Thread(Run) { IsBackground = true, Name = $"ac-{appliance.Ip}" };
    }

    /// <summary>
    /// Raised on the worker thread whenever the unit's flattened state changes (a notification, a poll,
    /// going offline). Handlers must return quickly.
    /// </summary>
    public event Action<AirConditionerState>? StateChanged;

    public string Id => appliance.Id;

    public ApplianceStatus Status
    {
        get
        {
            lock (gate)
            {
                return new ApplianceStatus
                {
                    Id = appliance.Id,
                    Ip = appliance.Ip,
                    Name = DisplayName,
                    Di = di,
                    Port = port,
                    Online = status == StatusOnline,
                    Status = status,
                };
            }
        }
    }

    /// <summary>The last state read from the unit; null until it has been read once.</summary>
    public AirConditionerState? State
    {
        get
        {
            lock (gate)
            {
                return state;
            }
        }
    }

    // The user's name, unless they left it at the address and the unit has one of its own.
    private string DisplayName => appliance.Name == appliance.Ip && deviceName is not null ? deviceName : appliance.Name;

    public void Start() => thread.Start();

    /// <summary>Asks the worker to stop; it deregisters its observations and closes the session on its own time.</summary>
    public void Stop() => stop.Cancel();

    public bool Join(TimeSpan timeout) => !thread.IsAlive || thread.Join(timeout);

    public void Rename(string name)
    {
        lock (gate)
        {
            appliance = appliance with { Name = name };
        }
    }

    /// <summary>
    /// Sends a command (see <see cref="AirConditioner.Command"/>) and waits for the unit's answer.
    /// </summary>
    /// <returns>True when the unit accepted it; false when it is not connected, the payload makes no
    /// sense, or the unit refused or did not answer.</returns>
    public async Task<bool> SendCommandAsync(string capability, string payload, CancellationToken ct)
    {
        lock (gate)
        {
            if (status != StatusOnline)
            {
                return false;
            }
        }

        var command = new PendingCommand(capability, payload);
        commands.Enqueue(command);
        try
        {
            return await command.Done.Task.WaitAsync(CommandTimeout, ct);
        }
        catch (Exception ex) when (ex is TimeoutException or OperationCanceledException)
        {
            // Marked done, so a worker that gets to it late skips it.
            command.Done.TrySetResult(false);
            if (ex is OperationCanceledException)
            {
                throw;
            }
            return false;
        }
    }

    private void Run()
    {
        var backoff = ReconnectMin;
        while (!stop.IsCancellationRequested)
        {
            var wasOnline = false;
            try
            {
                Serve(ref wasOnline);
            }
            catch (Exception) when (stop.IsCancellationRequested)
            {
                // Stopping: BouncyCastle reports an aborted handshake as internal_error - not worth a warning.
            }
            catch (Exception ex)
            {
                logger.LogWarning("Air conditioner {Name} ({Ip}): {Error}", Status.Name, appliance.Ip, ex.Message);
                logger.LogDebug(ex, "Air conditioner {Ip} session failure", appliance.Ip);
                SetStatus($"error: {ex.Message}");
            }
            finally
            {
                FailPendingCommands();
                GoOffline();
            }

            if (stop.IsCancellationRequested)
            {
                break;
            }
            lock (gate)
            {
                if (status == StatusOnline)
                {
                    status = "disconnected";
                }
            }

            if (wasOnline)
            {
                backoff = ReconnectMin;
            }
            stop.Token.WaitHandle.WaitOne(backoff);
            backoff = TimeSpan.FromTicks(Math.Min(backoff.Ticks * 2, ReconnectMax.Ticks));
        }
        SetStatus("stopped");
    }

    private void Serve(ref bool wasOnline)
    {
        SetStatus("discovering");
        var clientCredentials = credentials();
        var address = IPAddress.Parse(appliance.Ip);
        var dial = DiscoverPort(address, clientCredentials);

        SetStatus("connecting");
        using var connection = DtlsConnection.Open(address, dial, clientCredentials, stop.Token);
        lock (gate)
        {
            port = connection.Port;
        }
        logger.LogInformation("Air conditioner {Ip}: DTLS session on port {Port} ({Negotiated})", appliance.Ip, connection.Port, connection.Negotiated);

        var session = new CoapSession(connection.Send, connection.Receive, CoapSession.PrimerSzx(connection.FragmentLimit));
        ReadIdentity(session);
        var relations = Observe(session);
        try
        {
            Poll(session);
            var supported = AirConditioner.IsAirConditioner(resources);
            if (!supported)
            {
                logger.LogWarning("Device {Di} at {Ip} carries no air-conditioner resources; it is not reported", di, appliance.Ip);
            }
            SetStatus(supported ? StatusOnline : "unsupported");
            wasOnline = true;
            Publish();

            var nextPoll = Environment.TickCount64 + (long)pollInterval.TotalMilliseconds;
            var nextPing = Environment.TickCount64 + PingIntervalMs;
            var rereads = new Dictionary<string, long>();
            while (!stop.IsCancellationRequested)
            {
                while (commands.TryDequeue(out var command))
                {
                    Execute(session, command, rereads);
                }

                var now = Environment.TickCount64;
                foreach (var (href, due) in rereads.Where(x => x.Value <= now).ToList())
                {
                    rereads.Remove(href);
                    Refresh(session, href);
                    Publish();
                }
                if (now >= nextPoll)
                {
                    Poll(session);
                    Publish();
                    nextPoll = now + (long)pollInterval.TotalMilliseconds;
                }
                if (now >= nextPing)
                {
                    session.Ping();
                    nextPing = now + PingIntervalMs;
                }
                if (Environment.TickCount64 - session.LastHeard > SilenceLimitMs)
                {
                    throw new TimeoutException("the unit stopped answering");
                }

                if (session.Next(ReceiveSliceMs) is CoapMessage message)
                {
                    OnNotification(session, message, relations);
                }
            }
        }
        finally
        {
            if (stop.IsCancellationRequested)
            {
                Deregister(session, relations);
            }
        }
    }

    private int DiscoverPort(IPAddress address, ClientCredentials clientCredentials)
    {
        int? cached;
        lock (gate)
        {
            cached = port;
        }

        var candidates = cached is int last ? [last, .. DtlsPortProbe.CandidatePorts] : DtlsPortProbe.CandidatePorts;
        var responders = DtlsPortProbe.Probe(address, candidates, clientCredentials, stop.Token);
        if (responders.Count == 0)
        {
            throw new TimeoutException("no answer on any secure port - is the unit on the network?");
        }
        return cached is int known && responders.Contains(known) ? known : responders[0];
    }

    private void ReadIdentity(CoapSession session)
    {
        lock (gate)
        {
            if (di is not null)
            {
                return;
            }
        }

        var response = session.Get("/oic/d");
        var rep = response.IsSuccess ? Decode(response.Payload, "/oic/d") as JsonObject : null;
        var id = rep?["di"]?.GetValueKind() == System.Text.Json.JsonValueKind.String ? rep["di"]!.GetValue<string>().Trim() : null;
        if (string.IsNullOrEmpty(id))
        {
            throw new InvalidOperationException($"could not read the device id from /oic/d ({response.CodeText})");
        }

        var name = rep?["n"]?.GetValueKind() == System.Text.Json.JsonValueKind.String ? rep["n"]!.GetValue<string>().Trim() : null;
        lock (gate)
        {
            di = id;
            deviceName = string.IsNullOrEmpty(name) ? null : name;
        }
        logger.LogInformation("Air conditioner {Ip} is {Di} ({Name})", appliance.Ip, id, name);
    }

    /// <summary>Registers OBSERVE on every resource; a refusal only means that one is polled.</summary>
    private Dictionary<string, (string Href, byte[] Token)> Observe(CoapSession session)
    {
        var relations = new Dictionary<string, (string, byte[])>();
        foreach (var href in AirConditioner.Resources)
        {
            var token = RandomNumberGenerator.GetBytes(8);
            try
            {
                var response = session.Observe(href, token, register: true);
                if (!response.IsSuccess)
                {
                    logger.LogDebug("Air conditioner {Ip}: OBSERVE {Href} refused ({Code})", appliance.Ip, href, response.CodeText);
                    continue;
                }
                relations[Convert.ToHexString(token)] = (href, token);
                Store(href, response);
            }
            catch (TimeoutException)
            {
                logger.LogDebug("Air conditioner {Ip}: OBSERVE {Href} not answered", appliance.Ip, href);
            }
        }
        return relations;
    }

    private void Poll(CoapSession session)
    {
        foreach (var href in AirConditioner.Resources)
        {
            Refresh(session, href);
        }
    }

    /// <summary>Re-reads one resource. A timeout escapes: after three tries the session is gone.</summary>
    private void Refresh(CoapSession session, string href)
    {
        var response = session.Get(href);
        if (response.IsSuccess)
        {
            Store(href, response);
        }
        else
        {
            logger.LogDebug("Air conditioner {Ip}: GET {Href} -> {Code}", appliance.Ip, href, response.CodeText);
        }
    }

    private void OnNotification(CoapSession session, CoapMessage message, Dictionary<string, (string Href, byte[] Token)> relations)
    {
        if (!message.IsSuccess || !relations.TryGetValue(Convert.ToHexString(message.Token), out var relation))
        {
            return;
        }

        if (message.UInt(Coap.OptionBlock2) is uint block && Coap.ParseBlock2(block) is var (number, more, _) && (more || number > 0))
        {
            // The notification carried one block only: fetch the whole representation.
            Refresh(session, relation.Href);
        }
        else
        {
            Store(relation.Href, message);
        }
        Publish();
    }

    private void Execute(CoapSession session, PendingCommand command, Dictionary<string, long> rereads)
    {
        if (command.Done.Task.IsCompleted)
        {
            return; // the caller gave up waiting
        }

        if (AirConditioner.Command(command.Capability, command.Payload, resources) is not { } plan)
        {
            logger.LogWarning("Air conditioner {Ip}: {Capability} = '{Payload}' is not a valid command", appliance.Ip, command.Capability, command.Payload);
            command.Done.TrySetResult(false);
            return;
        }
        var (href, body) = plan;

        CoapMessage response;
        try
        {
            response = session.Post(href, OcfCbor.Encode(body));
        }
        catch (TimeoutException)
        {
            logger.LogWarning("Air conditioner {Ip}: no answer to {Capability} = {Payload}", appliance.Ip, command.Capability, command.Payload);
            command.Done.TrySetResult(false);
            return;
        }
        catch
        {
            command.Done.TrySetResult(false);
            throw;
        }

        if (!response.IsSuccess)
        {
            logger.LogWarning("Air conditioner {Ip} refused {Capability} = {Payload} ({Code})", appliance.Ip, command.Capability, command.Payload, response.CodeText);
            command.Done.TrySetResult(false);
            return;
        }

        logger.LogInformation("Air conditioner {Ip}: {Capability} = {Payload}", appliance.Ip, command.Capability, command.Payload);
        command.Done.TrySetResult(true);
        // The unit can revert a write it does not take, so read the real state back - not straight away.
        rereads[href] = Environment.TickCount64 + RereadDelayMs;
    }

    private void Deregister(CoapSession session, Dictionary<string, (string Href, byte[] Token)> relations)
    {
        foreach (var (href, token) in relations.Values)
        {
            try
            {
                session.Observe(href, token, register: false);
            }
            catch
            {
                return; // the unit is not answering - it drops the relations with the session anyway
            }
        }
    }

    private void Store(string href, CoapMessage response)
    {
        if (response.Payload.Length == 0)
        {
            return;
        }
        if (Decode(response.Payload, href) is JsonObject rep)
        {
            resources[href] = rep;
        }
    }

    private JsonNode? Decode(byte[] payload, string href)
    {
        try
        {
            return OcfCbor.Decode(payload);
        }
        catch (Exception ex) when (ex is CborContentException or InvalidOperationException or FormatException)
        {
            logger.LogDebug(ex, "Air conditioner {Ip}: {Href} is not valid CBOR", appliance.Ip, href);
            return null;
        }
    }

    private void Publish()
    {
        AirConditionerState? changed = null;
        lock (gate)
        {
            if (di is null || status != StatusOnline || !AirConditioner.IsAirConditioner(resources))
            {
                return;
            }

            var next = AirConditioner.Flatten(resources, di, DisplayName, online: true);
            if (next != state)
            {
                state = next;
                changed = next;
            }
        }
        Raise(changed);
    }

    private void GoOffline()
    {
        AirConditionerState? changed = null;
        lock (gate)
        {
            if (state is { Online: true })
            {
                state = state with { Online = false };
                changed = state;
            }
        }
        Raise(changed);
    }

    private void Raise(AirConditionerState? changed)
    {
        if (changed is null)
        {
            return;
        }
        try
        {
            StateChanged?.Invoke(changed);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "A state-change handler for {Ip} failed", appliance.Ip);
        }
    }

    private void FailPendingCommands()
    {
        while (commands.TryDequeue(out var command))
        {
            command.Done.TrySetResult(false);
        }
    }

    private void SetStatus(string value)
    {
        lock (gate)
        {
            status = value;
        }
    }

    private sealed class PendingCommand(string capability, string payload)
    {
        public string Capability { get; } = capability;

        public string Payload { get; } = payload;

        public TaskCompletionSource<bool> Done { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }
}
