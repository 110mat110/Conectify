using Conectify.Services.Library;
using Conectify.Services.Shelly.Models;
using Conectify.Shared.Library;
using Conectify.Shared.Library.Models.Services;
using Conectify.Shared.Library.Models.Websocket;
using Newtonsoft.Json;
using System.Diagnostics;
using System.Diagnostics.Metrics;
using System.Net.WebSockets;
using System.Runtime.CompilerServices;
using System.Text;
using System.Threading.Channels;

namespace Conectify.Services.Shelly.Services;

public interface IShellyService
{
    public Task ReceiveMessages(WebSocket webSocket, string? remoteIp = null, CancellationToken cancellationToken = default);
    Task SendValueToShelly(Database.Models.Values.Event action);

    /// <summary>
    /// The status a Gen1 device answered a poll with, in the shape a Gen2 device reports it. A poll is a snapshot, like
    /// NotifyFullStatus: it may be the state the device has been in for hours, so it reaches the server only when it
    /// differs from what was reported last.
    /// </summary>
    Task ReportPolledStatus(ShellyDeviceCacheItem device, Params status);
}

public class ShellyService(ShellyFactory shellyFactory, WebsocketCache cache, IServicesWebsocketClient websocketClient, IConnectorService connectorService, ILogger<ShellyService> logger, ShellyGen1Service gen1) : IShellyService
{
    private static readonly string[] SupportedEvents = ["double_push", "triple_push", "long_push", "single_push", "btn_down"];

    private static readonly JsonSerializerSettings SerializerSettings = new()
    {
        NullValueHandling = NullValueHandling.Ignore,
    };

    private static readonly TimeSpan FirstIdentifyRetry = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan MaxIdentifyRetry = TimeSpan.FromMinutes(1);
    private static readonly TimeSpan SendTimeout = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan LastValueTimeout = TimeSpan.FromSeconds(10);

    // The service is transient, the sockets outlive it - so the locks live with the socket.
    private static readonly ConditionalWeakTable<WebSocket, SemaphoreSlim> SendLocks = new();

    public async Task ReceiveMessages(WebSocket webSocket, string? remoteIp = null, CancellationToken cancellationToken = default)
    {
        using var connection = new CancellationTokenSource();
        var identifying = KeepAskingUntilIdentified(webSocket, connection.Token);
        try
        {
            await ReceiveLoop(webSocket, remoteIp, cancellationToken);
        }
        finally
        {
            connection.Cancel();
            await identifying;
        }
    }

    /// <summary>
    /// A device without a power meter reports nothing until its state changes, so it is asked who it is the moment it
    /// connects - and asked again until that answer has been processed. One answer is not enough: right after a restart
    /// of the whole system the database or the server may not be up yet, the answer then fails to process, and the
    /// device would stay unknown (and uncontrollable) until somebody flipped its switch by hand.
    /// </summary>
    private async Task KeepAskingUntilIdentified(WebSocket webSocket, CancellationToken ct)
    {
        var delay = FirstIdentifyRetry;
        try
        {
            while (!ct.IsCancellationRequested && webSocket.State == WebSocketState.Open && !IsIdentified(webSocket))
            {
                await SendMessage(webSocket, "Shelly.GetDeviceInfo", null);
                await Task.Delay(delay, ct);
                delay = delay * 2 > MaxIdentifyRetry ? MaxIdentifyRetry : delay * 2;
            }
        }
        catch (OperationCanceledException)
        {
            // the connection has ended
        }
        catch (Exception ex)
        {
            logger.LogWarning("Could not ask shelly for its identity: {message}", ex.Message);
        }
    }

    private bool IsIdentified(WebSocket webSocket) => cache.Cache.Values.Any(x => x.WebSocket == webSocket);

    /// <summary>
    /// Reads the socket and leaves the messages to <see cref="ProcessMessages"/>, which handles them one by one, in
    /// order. Reading must not wait for that: a pong is seen only while a receive is pending, and a message can take
    /// long to handle (10 s per sensor while the server is slow or restarting) - long enough for a device that is
    /// perfectly fine to miss its pong deadline and be dropped.
    /// </summary>
    private async Task ReceiveLoop(WebSocket webSocket, string? remoteIp, CancellationToken cancellationToken)
    {
        var inbox = Channel.CreateUnbounded<string>(new UnboundedChannelOptions { SingleReader = true, SingleWriter = true });
        var processing = ProcessMessages(inbox.Reader, webSocket, remoteIp);

        var buffer = new byte[1024 * 4];
        using var payload = new MemoryStream();
        try
        {
            while (true)
            {
                var result = await webSocket.ReceiveAsync(new ArraySegment<byte>(buffer), cancellationToken);

                if (result.CloseStatus.HasValue)
                {
                    logger.LogInformation("Shelly {device} closed its connection", Describe(webSocket, remoteIp));
                    await webSocket.CloseAsync(result.CloseStatus.Value, result.CloseStatusDescription, CancellationToken.None);
                    return;
                }

                payload.Write(buffer, 0, result.Count);

                // A status message can outgrow the buffer. Parsing a single frame would hand the
                // deserializer truncated JSON and the whole message would be thrown away.
                if (!result.EndOfMessage)
                {
                    continue;
                }

                inbox.Writer.TryWrite(Encoding.UTF8.GetString(payload.ToArray()));
                payload.SetLength(0);
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // the service is shutting down
        }
        catch (Exception ex) when (ex is WebSocketException or OperationCanceledException)
        {
            // The device went away without a word - no power, no wifi - and stopped answering pings, so the socket
            // has been aborted. That is what shows the device offline; it takes its entry back when it reconnects.
            logger.LogWarning("Shelly {device} lost its connection: {message}", Describe(webSocket, remoteIp), WhyLost(ex));
        }
        finally
        {
            // What did arrive is still handled.
            inbox.Writer.TryComplete();
            await processing;
        }
    }

    private async Task ProcessMessages(ChannelReader<string> inbox, WebSocket webSocket, string? remoteIp)
    {
        await foreach (var message in inbox.ReadAllAsync())
        {
            await ProcessMessage(message, webSocket, remoteIp);
        }
    }

    private async Task ProcessMessage(string message, WebSocket webSocket, string? remoteIp)
    {
        var sw = Stopwatch.StartNew();
        try
        {
            var deserialized = JsonConvert.DeserializeObject<ShellyWS>(message, SerializerSettings);

            if (deserialized is not null)
            {
                logger.LogDebug("RECEIVED: {msg}", message);
                await ReadMessage(deserialized, message, webSocket, remoteIp);
            }
        }
        catch (Exception ex)
        {
            logger.LogError("Shelly ws message failed! : {message}", message);
            logger.LogError(ex, "Shelly message read failed");
        }
        finally
        {
            sw.Stop();
            cache.ProcessInboundDuration(sw.Elapsed);
        }
    }

    /// <summary>An aborted socket throws just "Aborted" - the reason (no pong, connection reset) sits further in.</summary>
    private static string WhyLost(Exception ex)
    {
        for (var inner = ex; inner is not null; inner = inner is AggregateException all ? all.InnerExceptions.FirstOrDefault() : inner.InnerException)
        {
            if (inner is WebSocketException)
            {
                return inner.Message;
            }
        }

        return ex.Message;
    }

    /// <summary>A device that has reconnected meanwhile is on a newer socket - this one then belongs to nobody.</summary>
    private string Describe(WebSocket webSocket, string? remoteIp)
    {
        var device = cache.Cache.Values.FirstOrDefault(x => x.WebSocket == webSocket);
        var name = device is null ? "(not identified or already reconnected)" : $"{device.DisplayName} [{device.ShellyId}]";
        return remoteIp is null ? name : $"{name} from {remoteIp}";
    }

    private async Task ReadMessage(ShellyWS message, string rawMessage, WebSocket source, string? remoteIp)
    {
        var src = message.Src;

        if (string.IsNullOrEmpty(src))
        {
            return;
        }

        if (message.Error is not null)
        {
            // Without this a refused command (Switch.Set) vanished without a trace - the device just did nothing.
            logger.LogWarning("Shelly {src} refused a request: {code} {message}{hint}", src, message.Error.Code, message.Error.Message,
                message.Error.Code == 401 ? " - the device has authentication enabled, turn it off in its web UI" : "");
            return;
        }

        if (cache.Cache.TryGetValue(src, out ShellyDeviceCacheItem? shelly) && shelly.Shelly is not null)
        {
            // Keeps the dashboard's view current (address, firmware, relay and power state) and
            // re-points the entry at the current socket when a device reconnects.
            shelly.Record(message, source, remoteIp);
            await WebsocketStateInput(message, shelly, IsSnapshot(message));

            // Shelly.GetStatus answers with the same payload a notification puts under "params",
            // only under "result" - so it needs a second read to be seen as a status at all.
            var status = AsStatus(rawMessage);
            if (status is not null)
            {
                shelly.Record(status, source, remoteIp);
                await WebsocketStateInput(status, shelly, snapshot: true);
            }

            await SyncCoverMetadata(shelly);
        }
        else
        {
            await InitializeShelly(message, source, src, remoteIp);
        }
    }

    /// <summary>
    /// Re-reads a reply whose "result" carries a device status. Replies that carry something else
    /// (device info, wifi status) deserialize into an empty status and are ignored downstream.
    /// </summary>
    private static ShellyWS? AsStatus(string rawMessage)
    {
        var reply = JsonConvert.DeserializeObject<ShellyStatusReply>(rawMessage, SerializerSettings);

        return reply?.Result is null
            ? null
            : new ShellyWS { Src = reply.Src, Params = reply.Result };
    }

    /// <summary>
    /// Only NotifyStatus means something has just changed. NotifyFullStatus (sent on every connect) and a reply to
    /// Shelly.GetStatus describe the state as it is, which may well be the state it has been in for hours.
    /// </summary>
    private static bool IsSnapshot(ShellyWS message) => !string.Equals(message.Method, "NotifyStatus", StringComparison.OrdinalIgnoreCase);

    public async Task ReportPolledStatus(ShellyDeviceCacheItem device, Params status)
    {
        var message = new ShellyWS { Src = device.ShellyId, Params = status };
        device.Record(message, null, null);
        await WebsocketStateInput(message, device, snapshot: true);
    }

    /// <summary>
    /// Turns a status into events. A NotifyStatus carries only what changed, so every value may be missing - missing
    /// means "not part of this message", never off or 0. Components are matched to sensors by their channel number.
    /// </summary>
    private async Task WebsocketStateInput(ShellyWS message, ShellyDeviceCacheItem shelly, bool snapshot)
    {
        if (shelly.Shelly is null || message.Params is null)
        {
            return;
        }

        var parameters = message.Params;

        foreach (var (channel, state) in parameters.Switches())
        {
            var sw = shelly.Shelly.Switches.FirstOrDefault(x => x.ShellyId == channel);
            if (sw is null)
            {
                logger.LogDebug("Shelly {id} reports switch:{channel}, which its model does not have", shelly.ShellyId, channel);
                continue;
            }

            if (state.Output is bool output)
            {
                await SendRelayState(sw.SensorId, "Light", output, snapshot);
            }

            // Any message about the switch moves the power average along, even one without a reading.
            if (sw.Power is not null)
            {
                await SendPower(sw.Power.SensorId, state.apower);
            }
        }

        if (parameters.Cover0?.State is not null)
        {
            await SendCoverState(parameters.Cover0.State, shelly, snapshot);
        }

        // Only a calibrated cover knows its position - one that is not never gets a position reading.
        if (parameters.Cover0?.CurrentPos is int position && shelly.Shelly.CoverPositionSensorId is Guid positionSensorId)
        {
            await SendState(positionSensorId, "Position", position, snapshot);
        }

        // Only a cover with slat control reports slats at all - one without it never gets a tilt reading.
        if (parameters.Cover0?.SlatPos is float slat && shelly.Shelly.Tilt is { } tilt)
        {
            await SendState(tilt.SensorId, "Tilt", slat, snapshot);
        }

        foreach (var buttonEvent in parameters.events ?? [])
        {
            await SendInputEvent(buttonEvent, shelly);
        }

        if (parameters.em0 is not null && shelly.Shelly.Powers.FirstOrDefault(x => x.ShellyId == 0) is { } emMeter)
        {
            await SendPower(emMeter.SensorId, parameters.em0.total_act_power is float total ? Math.Abs(total) : null);
        }

        if (parameters.Pm0 is not null && shelly.Shelly.Powers.FirstOrDefault(x => x.ShellyId == 0) is { } pmMeter)
        {
            await SendPower(pmMeter.SensorId, parameters.Pm0.apower);
        }
    }

    private async Task SendInputEvent(Models.Event buttonEvent, ShellyDeviceCacheItem shelly)
    {
        if (buttonEvent.@event is null || !SupportedEvents.Contains(buttonEvent.@event) || buttonEvent.id is not int inputId)
        {
            return;
        }

        if (buttonEvent.component is not null && !buttonEvent.component.StartsWith("input", StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        var input = shelly.Shelly.DetachedInputs.FirstOrDefault(x => x.ShellyId == inputId);
        if (input is null)
        {
            logger.LogDebug("Shelly {id} reports {event} on input:{input}, which has no sensor", shelly.ShellyId, buttonEvent.@event, inputId);
            return;
        }

        var evnt = new WebsocketEvent()
        {
            Id = Guid.NewGuid(),
            Name = "Input",
            TimeCreated = DateTimeOffset.Now.ToUnixTimeMilliseconds(),
            SourceId = input.SensorId,
            Type = buttonEvent.@event,
        };
        await websocketClient.SendMessageAsync(evnt);
    }

    /// <summary>
    /// In cover mode SW-0 stands for "up" (open) and SW-1 for "down" (close): the running direction reads 100,
    /// the other one 0, and both read 0 once the cover stands still.
    /// </summary>
    private async Task SendCoverState(string state, ShellyDeviceCacheItem shelly, bool snapshot)
    {
        if (shelly.Shelly.Switches.Count < 2)
        {
            return;
        }

        var motion = ShellyDeviceCacheItem.ToMotion(state);
        await SendRelayState(shelly.Shelly.Switches[CoverUpChannel].SensorId, "Cover", motion == CoverMotion.Opening, snapshot);
        await SendRelayState(shelly.Shelly.Switches[CoverDownChannel].SensorId, "Cover", motion == CoverMotion.Closing, snapshot);
    }

    /// <summary>
    /// A device repeats its whole state each time it connects - after a power cut, a restart of this service or of the
    /// device itself. Forwarded as is, a light that has been off all along would look as if it had just been switched
    /// off, and every rule waiting for that would fire. So a snapshot is reported only when it tells the system
    /// something new; a real change (NotifyStatus) is always reported.
    /// </summary>
    /// <param name="numericValue">In % - a relay reads 0 or 100, slats their position.</param>
    private async Task SendState(Guid sensorId, string name, float numericValue, bool snapshot)
    {
        if (snapshot && await IsAlreadyReported(sensorId, numericValue))
        {
            logger.LogDebug("Sensor {sensorId} already reads {value}, not reporting the snapshot again", sensorId, numericValue);
            return;
        }

        var value = new WebsocketEvent()
        {
            Id = Guid.NewGuid(),
            Name = name,
            NumericValue = numericValue,
            StringValue = "",
            TimeCreated = DateTimeOffset.Now.ToUnixTimeMilliseconds(),
            Unit = "%",
            SourceId = sensorId,
            Type = Constants.Events.Value,
        };

        // Remembered only once it has gone out - a state the server missed must not be held back next time.
        if (await websocketClient.SendMessageAsync(value))
        {
            cache.ReportedStates[sensorId] = numericValue;
        }
    }

    private Task SendRelayState(Guid sensorId, string name, bool on, bool snapshot) =>
        SendState(sensorId, name, on ? 100f : 0f, snapshot);

    private async Task<bool> IsAlreadyReported(Guid sensorId, float numericValue)
    {
        if (cache.ReportedStates.TryGetValue(sensorId, out var reported))
        {
            return reported == numericValue;
        }

        // Nothing reported since this service started, but the server remembers what was reported before it.
        if (await LoadLastReportedValue(sensorId) is not float lastValue)
        {
            return false;
        }

        cache.ReportedStates.TryAdd(sensorId, lastValue);
        return lastValue == numericValue;
    }

    /// <summary>
    /// What the server holds for the sensor, null when it holds nothing or cannot be asked - then the state is
    /// reported: better a rule that fires once too often than a state the server never learns about.
    /// </summary>
    private async Task<float?> LoadLastReportedValue(Guid sensorId)
    {
        try
        {
            using var timeout = new CancellationTokenSource(LastValueTimeout);
            var last = await connectorService.LoadLastValue(sensorId, timeout.Token);
            return last?.NumericValue;
        }
        catch (Exception ex)
        {
            logger.LogWarning("Could not load the last value of sensor {sensorId}, reporting the state anyway: {message}", sensorId, ex.Message);
            return null;
        }
    }

    /// <param name="reading">Null for a message of the meter that carries no reading - it still lets a due minute average out.</param>
    private async Task SendPower(Guid sensorId, float? reading)
    {
        var buffer = cache.PowerBuffers.GetOrAdd(sensorId, _ => new PowerReportBuffer());

        if (reading is not null && buffer.NeedsBaseline)
        {
            buffer.SetBaseline(await LoadLastReportedValue(sensorId));
        }

        if (buffer.Process(reading, DateTime.UtcNow) is not float toReport)
        {
            return;
        }

        var message = new WebsocketEvent()
        {
            Id = Guid.NewGuid(),
            Name = "Power",
            NumericValue = toReport,
            StringValue = "",
            TimeCreated = DateTimeOffset.Now.ToUnixTimeMilliseconds(),
            Unit = "W",
            SourceId = sensorId,
            Type = Constants.Events.Value,
        };

        await websocketClient.SendMessageAsync(message);
    }

    private async Task InitializeShelly(ShellyWS message, WebSocket source, string src, string? remoteIp)
    {
        if (message.Result is not null && !string.IsNullOrEmpty(message.Result.Model))
        {
            var shellyModel = await shellyFactory.GetShelly(message.Result.Model, src, message.Result.Name ?? string.Empty);

            if (shellyModel is null)
            {
                logger.LogWarning("Cannot load shelly {model}", message.Result.Model);
                return;
            }

            if (!cache.Cache.TryAdd(src, new ShellyDeviceCacheItem()
            {
                ShellyId = src,
                WebSocket = source,
                Shelly = shellyModel,
            }))
            {
                cache.Cache[src].Shelly = shellyModel;
            }

            var device = cache.Cache[src];
            device.Record(message, source, remoteIp);
            logger.LogInformation("Updating shelly info scr: {src}", src);

            if (message.Result.AuthEn)
            {
                // Shelly.GetDeviceInfo and the device's own status notifications need no password, so such a device
                // shows up and reports its state - but its commands (Switch.Set, GetStatus) can be refused.
                logger.LogWarning("Shelly {src} has authentication enabled, it may refuse commands from this service", src);
            }

            // Whatever the device announced before we knew what it was would otherwise be dropped,
            // and with it the relay state that makes the light appear in the system.
            if (cache.PendingStatus.TryRemove(src, out var pending))
            {
                device.Record(pending, source, remoteIp);
                await WebsocketStateInput(pending, device, IsSnapshot(pending));
            }

            // Its current state, so the server hears about the device without anyone touching it.
            // The reply also carries wifi.sta_ip - the address the dashboard links to, which the
            // socket cannot supply because in Docker that is only the NAT address.
            await SendMessage(source, "Shelly.GetStatus", null);

            // GetDeviceInfo of a 2PM carries its profile, so the mode may be known already.
            await SyncCoverMetadata(device);
        }
        else
        {
            // Held until the device identifies itself, then replayed above.
            if (message.Params is not null)
            {
                cache.PendingStatus[src] = message;
            }

            await SendMessage(source, "Shelly.GetDeviceInfo", null);
            logger.LogInformation("Requesting shelly {src} for more info", src);
        }
    }

    private async Task SendMessage(string deviceId, string method, object? parameters)
    {
        // Both of these used to return silently, so a command that got this far simply vanished.
        if (!cache.Cache.TryGetValue(deviceId, out ShellyDeviceCacheItem? cacheItem))
        {
            logger.LogWarning("Cannot send {method}: shelly {deviceId} is not in the cache", method, deviceId);
            return;
        }

        // Kept in the cache: the dashboard shows the device offline (dropping it made it vanish instead), and it takes
        // its entry back the moment it reconnects.
        if (cacheItem.WebSocket?.State is not WebSocketState.Open)
        {
            logger.LogWarning("Cannot send {method}: shelly {deviceId} is offline (socket {state})",
                method, deviceId, cacheItem.WebSocket?.State.ToString() ?? "missing");
            return;
        }

        await SendMessage(cacheItem.WebSocket, method, parameters);
    }

    private async Task SendMessage(WebSocket ws, string method, object? parameters)
    {
        var outboundWs = new OutboundWS()
        {
            method = method,
            Params = parameters,
        };
        var rawString = JsonConvert.SerializeObject(outboundWs);
        var msg = Encoding.UTF8.GetBytes(rawString);

        // A websocket takes one send at a time, and commands, status requests and identity requests come from
        // different threads - a second send while one is running throws and the command is lost. A send that does not
        // finish in time aborts the socket, which ends its receive loop; the device then connects again.
        var sendLock = SendLocks.GetValue(ws, _ => new SemaphoreSlim(1, 1));
        using var timeout = new CancellationTokenSource(SendTimeout);
        await sendLock.WaitAsync(timeout.Token);
        try
        {
            await ws.SendAsync(new ArraySegment<byte>(msg, 0, msg.Length), WebSocketMessageType.Text, true, timeout.Token);
        }
        finally
        {
            sendLock.Release();
        }
        logger.LogInformation("SENT TO SHELLY: {msg}", rawString);
    }

    public async Task SendValueToShelly(Database.Models.Values.Event evnt)
    {
        var sw = Stopwatch.StartNew();
        var shelly = cache.Cache.Values.FirstOrDefault(x =>
            x.Shelly.Switches.Any(x => x.ActuatorId == evnt.DestinationId) || x.Shelly.Tilt?.ActuatorId == evnt.DestinationId);
        if (shelly is null)
        {
            // Spell out what the service actually holds - the answer to "is it initialized" is the
            // difference between an empty list here and a list that just does not contain the id.
            var known = cache.Cache.Values
                .SelectMany(device => device.Shelly.Switches
                    .Select(sw => $"{device.ShellyId}/SW-{sw.ShellyId}={sw.ActuatorId}")
                    .Concat(device.Shelly.Tilt is { } tilt ? [$"{device.ShellyId}/Tilt={tilt.ActuatorId}"] : []))
                .ToList();

            logger.LogWarning("Target actuator not found. ID: {id}. Cached devices: {deviceCount}, known actuators: {known}",
                evnt.DestinationId, cache.Cache.Count, known.Count == 0 ? "(none)" : string.Join(", ", known));
            return;
        }

        var target = shelly.Shelly.Switches.FirstOrDefault(x => x.ActuatorId == evnt.DestinationId);

        if (target is null)
        {
            await SendTiltCommand(shelly, evnt.NumericValue);
        }
        else if (shelly.IsGen1)
        {
            await gen1.SwitchRelay(shelly, target.ShellyId, evnt.NumericValue != 0);
        }
        else if (shelly.IsCover)
        {
            await SendCoverCommand(shelly, target.ShellyId, evnt.NumericValue != 0);
        }
        else
        {
            await SendMessage(shelly.ShellyId, "Switch.Set", new { id = target.ShellyId, on = evnt.NumericValue != 0 });
        }

        sw.Stop();
        cache.ProcessOutbandDuration(sw.Elapsed);
    }

    /// <summary>
    /// SW-0 opens (up), SW-1 closes (down). A non-zero value starts that direction - the device itself reverses a
    /// cover that is running the other way. Zero stops the cover, unless it is known to run the other way: the UI
    /// zeroes the old direction when the opposite one is pressed, and that must not stop the new movement.
    /// </summary>
    private async Task SendCoverCommand(ShellyDeviceCacheItem shelly, int channel, bool run)
    {
        if (channel is not (CoverUpChannel or CoverDownChannel))
        {
            logger.LogWarning("Shelly {id} is in cover mode, SW-{channel} has no meaning there", shelly.ShellyId, channel);
            return;
        }

        var up = channel == CoverUpChannel;

        if (run)
        {
            shelly.CoverMotion = up ? CoverMotion.Opening : CoverMotion.Closing;
            await SendMessage(shelly.ShellyId, up ? "Cover.Open" : "Cover.Close", new { id = 0 });
            return;
        }

        var otherDirection = up ? CoverMotion.Closing : CoverMotion.Opening;
        if (shelly.CoverMotion == otherDirection)
        {
            logger.LogDebug("Shelly {id} runs {motion}, ignoring stop of SW-{channel}", shelly.ShellyId, shelly.CoverMotion, channel);
            return;
        }

        shelly.CoverMotion = CoverMotion.Stopped;
        await SendMessage(shelly.ShellyId, "Cover.Stop", new { id = 0 });
    }

    /// <summary>
    /// Turns the slats to the given % (0 closed, 100 open); the cover itself stays where it is. The device takes it
    /// only when calibrated and with slat control enabled - otherwise it answers with an error, which gets logged.
    /// </summary>
    private async Task SendTiltCommand(ShellyDeviceCacheItem shelly, float? value)
    {
        if (!shelly.IsCover)
        {
            logger.LogWarning("Shelly {id} is not in cover mode, it has no slats to tilt", shelly.ShellyId);
            return;
        }

        if (value is not float slat || !float.IsFinite(slat))
        {
            logger.LogWarning("Shelly {id}: tilt {value} is not a position", shelly.ShellyId, value);
            return;
        }

        await SendMessage(shelly.ShellyId, "Cover.GoToPosition", new { id = 0, slat_pos = (int)Math.Round(Math.Clamp(slat, 0, 100)) });
    }

    private const int CoverUpChannel = 0;
    private const int CoverDownChannel = 1;

    private const string IoTypeMetadata = "IOType";
    private const string CoverDownMetadata = Constants.Metadatas.CoverDown;
    private const string CoverTiltMetadata = Constants.Metadatas.CoverTilt;
    private const string CoverPositionMetadata = Constants.Metadatas.CoverPosition;
    private static readonly TimeSpan MetadataSyncRetry = TimeSpan.FromMinutes(1);
    private static readonly TimeSpan MetadataSyncTimeout = TimeSpan.FromSeconds(10);

    /// <summary>
    /// Shapes the 2PM's actuators after the mode it runs in, through the same metadata a person would set by hand:
    /// in cover mode SW-0 gets IOType "Cover", CoverDown = SW-1, CoverTilt = the tilt actuator and CoverPosition = the
    /// position sensor, so the UI shows one up/stop/down control with the position and a slat slider. Back in
    /// switch mode only an IOType "Cover" is turned back into "Binary" - a type set by hand is left alone. Runs once
    /// per mode change (and once after this service starts), only writes what differs.
    /// </summary>
    private async Task SyncCoverMetadata(ShellyDeviceCacheItem shelly)
    {
        if (shelly.Shelly is not Models.Shelly.Shelly2PMG3 || shelly.Shelly.Switches.Count < 2 || !shelly.ModeKnown)
        {
            return;
        }

        var isCover = shelly.IsCover;
        if (shelly.MetadataSyncedForCover == isCover || DateTimeOffset.Now - shelly.LastMetadataSyncFailure < MetadataSyncRetry)
        {
            return;
        }

        var up = shelly.Shelly.Switches[CoverUpChannel].ActuatorId;
        var down = shelly.Shelly.Switches[CoverDownChannel].ActuatorId;

        try
        {
            using var timeout = new CancellationTokenSource(MetadataSyncTimeout);
            var metadata = (await connectorService.LoadActuatorMetadata(up, timeout.Token)).ToList();
            var ioType = metadata.FirstOrDefault(m => m.Name == IoTypeMetadata)?.StringValue;

            List<Tuple<Guid, MetadataServiceConnector>> toSend = [];
            if (isCover)
            {
                if (ioType != "Cover")
                {
                    toSend.Add(new(up, new MetadataServiceConnector { MetadataName = IoTypeMetadata, StringValue = "Cover", MinVal = 0, MaxVal = 100 }));
                }

                var coverDown = metadata.FirstOrDefault(m => m.MetadataId == Constants.Metadatas.CoverDownMetadata || m.Name == CoverDownMetadata)?.StringValue;
                if (!Guid.TryParse(coverDown, out var linked) || linked != down)
                {
                    toSend.Add(new(up, new MetadataServiceConnector { MetadataName = CoverDownMetadata, StringValue = down.ToString() }));
                }

                // Linked on every cover - the UI shows the slider only once the slats have reported a position.
                if (shelly.Shelly.Tilt is { } tilt)
                {
                    var coverTilt = metadata.FirstOrDefault(m => m.Name == CoverTiltMetadata)?.StringValue;
                    if (!Guid.TryParse(coverTilt, out var linkedTilt) || linkedTilt != tilt.ActuatorId)
                    {
                        toSend.Add(new(up, new MetadataServiceConnector { MetadataName = CoverTiltMetadata, StringValue = tilt.ActuatorId.ToString() }));
                    }
                }

                // A sensor, not an actuator - the position is only shown. Linked on every cover, like the slats.
                if (shelly.Shelly.CoverPositionSensorId is Guid positionSensorId)
                {
                    var coverPosition = metadata.FirstOrDefault(m => m.Name == CoverPositionMetadata)?.StringValue;
                    if (!Guid.TryParse(coverPosition, out var linkedPosition) || linkedPosition != positionSensorId)
                    {
                        toSend.Add(new(up, new MetadataServiceConnector { MetadataName = CoverPositionMetadata, StringValue = positionSensorId.ToString() }));
                    }
                }
            }
            else if (ioType == "Cover")
            {
                toSend.Add(new(up, new MetadataServiceConnector { MetadataName = IoTypeMetadata, StringValue = "Binary", MinVal = 0, MaxVal = 100 }));
            }

            if (toSend.Count > 0 && !await connectorService.SendMetadataForActuator(toSend, timeout.Token))
            {
                logger.LogWarning("Shelly {id}: actuator metadata for {mode} mode were not fully written{hint}", shelly.ShellyId,
                    isCover ? "cover" : "switch", isCover ? " - do the CoverDown, CoverTilt and CoverPosition metadata types exist and are they exclusive?" : "");
                shelly.LastMetadataSyncFailure = DateTimeOffset.Now;
                return;
            }

            shelly.MetadataSyncedForCover = isCover;
            shelly.LastMetadataSyncFailure = DateTimeOffset.MinValue;
            if (toSend.Count > 0)
            {
                logger.LogInformation("Shelly {id}: actuator metadata set for {mode} mode", shelly.ShellyId, isCover ? "cover" : "switch");
            }
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Shelly {id}: syncing actuator metadata failed, retrying later", shelly.ShellyId);
            shelly.LastMetadataSyncFailure = DateTimeOffset.Now;
        }
    }
}
