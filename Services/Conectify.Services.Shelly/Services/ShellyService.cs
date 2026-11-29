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

namespace Conectify.Services.Shelly.Services;

public interface IShellyService
{
    public Task ReceiveMessages(WebSocket webSocket, string? remoteIp = null, CancellationToken cancellationToken = default);
    Task SendValueToShelly(Database.Models.Values.Event action);
}

public class ShellyService(ShellyFactory shellyFactory, WebsocketCache cache, IServicesWebsocketClient websocketClient, IConnectorService connectorService, ILogger<ShellyService> logger) : IShellyService
{
    private static readonly string[] SupportedEvents = ["double_push", "triple_push", "long_push", "single_push", "btn_down"];

    private static readonly JsonSerializerSettings SerializerSettings = new()
    {
        NullValueHandling = NullValueHandling.Ignore,
    };

    private static readonly TimeSpan FirstIdentifyRetry = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan MaxIdentifyRetry = TimeSpan.FromMinutes(1);
    private static readonly TimeSpan SendTimeout = TimeSpan.FromSeconds(10);

    // The service is transient, the sockets outlive it - so the locks live with the socket.
    private static readonly ConditionalWeakTable<WebSocket, SemaphoreSlim> SendLocks = new();

    public async Task ReceiveMessages(WebSocket webSocket, string? remoteIp = null, CancellationToken cancellationToken = default)
    {
        using var connection = new CancellationTokenSource();
        var identifying = KeepAskingUntilIdentified(webSocket, connection.Token);
        try
        {
            await ReceiveLoop(webSocket, remoteIp);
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

    private async Task ReceiveLoop(WebSocket webSocket, string? remoteIp)
    {
        var buffer = new byte[1024 * 4];
        using var payload = new MemoryStream();
        WebSocketReceiveResult result;
        do
        {
            result = await webSocket.ReceiveAsync(new ArraySegment<byte>(buffer), CancellationToken.None);

            if (result.CloseStatus.HasValue)
            {
                break;
            }

            payload.Write(buffer, 0, result.Count);

            // A status message can outgrow the buffer. Parsing a single frame would hand the
            // deserializer truncated JSON and the whole message would be thrown away.
            if (!result.EndOfMessage)
            {
                continue;
            }

            var message = Encoding.UTF8.GetString(payload.ToArray());
            payload.SetLength(0);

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
        } while (!result.CloseStatus.HasValue);

        await webSocket.CloseAsync(result.CloseStatus.Value, result.CloseStatusDescription, CancellationToken.None);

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
            await WebsocketStateInput(message, shelly);

            // Shelly.GetStatus answers with the same payload a notification puts under "params",
            // only under "result" - so it needs a second read to be seen as a status at all.
            var status = AsStatus(rawMessage);
            if (status is not null)
            {
                shelly.Record(status, source, remoteIp);
                await WebsocketStateInput(status, shelly);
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

    private async Task WebsocketStateInput(ShellyWS message, ShellyDeviceCacheItem shelly)
    {
        if (shelly.Shelly is null || message.Params is null)
        {
            return;
        }


        if (message.Params.Switch0?.Output is not null)
        {
            var value = new WebsocketEvent()
            {
                Id = Guid.NewGuid(),
                Name = "Light",
                NumericValue = message.Params.Switch0.Output.Value ? 100 : 0,
                StringValue = "",
                TimeCreated = DateTimeOffset.Now.ToUnixTimeMilliseconds(),
                Unit = "%",
                SourceId = shelly.Shelly.Switches[0].SensorId,
                Type = Constants.Events.Value,
            };

            await websocketClient.SendMessageAsync(value);
        }

        if (message.Params.Switch0?.aenergy is not null && shelly.Shelly.Switches[0].Power?.SensorId is not null)
        {
            await SendPower(CalculatePower(message.Params.Switch0?.aenergy?.ByMinute?[0]), shelly.Shelly.Switches[0].Power!.SensorId);
        }

        if (message.Params.Switch1?.Output is not null)
        {
            var value = new WebsocketEvent()
            {
                Id = Guid.NewGuid(),
                Name = "Light",
                NumericValue = message.Params.Switch1.Output.Value ? 100 : 0,
                StringValue = "",
                TimeCreated = DateTimeOffset.Now.ToUnixTimeMilliseconds(),
                Unit = "%",
                SourceId = shelly.Shelly.Switches[1].SensorId,
                Type = Constants.Events.Value,
            };

            await websocketClient.SendMessageAsync(value);
        }

        if (message.Params.Switch1?.aenergy is not null && shelly.Shelly.Switches[1]?.Power?.SensorId is not null)
        {
            await SendPower(CalculatePower(message.Params.Switch1?.aenergy?.ByMinute?[0]), shelly.Shelly.Switches[1].Power!.SensorId);
        }
        if (message.Params.Switch2?.Output is not null)
        {
            var value = new WebsocketEvent()
            {
                Id = Guid.NewGuid(),
                Name = "Light",
                NumericValue = message.Params.Switch2.Output.Value ? 100 : 0,
                StringValue = "",
                TimeCreated = DateTimeOffset.Now.ToUnixTimeMilliseconds(),
                Unit = "%",
                SourceId = shelly.Shelly.Switches[2].SensorId,
                Type = Constants.Events.Value,
            };

            await websocketClient.SendMessageAsync(value);
        }
        else
        if (message.Params.Switch2 is not null)
        {
            var value = new WebsocketEvent()
            {
                Id = Guid.NewGuid(),
                Name = "Light",
                NumericValue = message.Params.Switch2.on ? 100 : 0,
                StringValue = "",
                TimeCreated = DateTimeOffset.Now.ToUnixTimeMilliseconds(),
                Unit = "%",
                SourceId = shelly.Shelly.Switches[2].SensorId,
                Type = Constants.Events.Value,
            };

            await websocketClient.SendMessageAsync(value);

            if (message.Params.Switch2?.aenergy is not null && shelly.Shelly.Switches[2].Power?.SensorId is not null)
            {
                await SendPower(CalculatePower(message.Params.Switch2?.aenergy?.ByMinute?[0]), shelly.Shelly.Switches[2].Power!.SensorId);
            }
        }

        if (message.Params.Cover0?.State is not null)
        {
            await SendCoverState(message.Params.Cover0.State, shelly);
        }

        if (message.Params.events is not null && message.Params.events.Length != 0 && SupportedEvents.Contains(message.Params.events[0].@event))
        {
            var input = message.Params.events[0]?.id;

            if (input is null)
            {
                return;
            }

            var evnt = new WebsocketEvent()
            {
                Id = Guid.NewGuid(),
                Name = "Input",
                TimeCreated = DateTimeOffset.Now.ToUnixTimeMilliseconds(),
                SourceId = shelly.Shelly.DetachedInputs[input.Value].SensorId,
                Type = message.Params.events[0].@event!,
            };
            await websocketClient.SendMessageAsync(evnt);
        }

        //Powermeter
        if (message.Params.em0 is not null)
        {
            var measuredPower = Math.Abs(message.Params?.em0?.total_act_power ?? 0);
            await SendPower(measuredPower, shelly.Shelly.Powers[0].SensorId);
        }

        if (message?.Params?.Pm0?.apower is not null && shelly.Shelly.Powers[0] is not null)
        {

            var measuredPower = message.Params?.Pm0?.apower;
            await SendPower(measuredPower, shelly.Shelly.Powers[0].SensorId);
        }
    }

    /// <summary>
    /// In cover mode SW-0 stands for "up" (open) and SW-1 for "down" (close): the running direction reads 100,
    /// the other one 0, and both read 0 once the cover stands still.
    /// </summary>
    private async Task SendCoverState(string state, ShellyDeviceCacheItem shelly)
    {
        if (shelly.Shelly.Switches.Count < 2)
        {
            return;
        }

        var motion = ShellyDeviceCacheItem.ToMotion(state);
        await SendDirection(shelly.Shelly.Switches[CoverUpChannel].SensorId, motion == CoverMotion.Opening);
        await SendDirection(shelly.Shelly.Switches[CoverDownChannel].SensorId, motion == CoverMotion.Closing);
    }

    private async Task SendDirection(Guid sensorId, bool running)
    {
        var value = new WebsocketEvent()
        {
            Id = Guid.NewGuid(),
            Name = "Cover",
            NumericValue = running ? 100 : 0,
            StringValue = "",
            TimeCreated = DateTimeOffset.Now.ToUnixTimeMilliseconds(),
            Unit = "%",
            SourceId = sensorId,
            Type = Constants.Events.Value,
        };

        await websocketClient.SendMessageAsync(value);
    }

    private async Task SendPower(float? pwr, Guid sensorId)
    {
        var res = cache.ProcessFrequentValue(sensorId, pwr, TimeSpan.FromMinutes(1));

        if (res is null)
        {
            return;
        }

        var message = new WebsocketEvent()
        {
            Id = Guid.NewGuid(),
            Name = "Power",
            NumericValue = res,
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
                await WebsocketStateInput(pending, device);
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

        if (cacheItem.WebSocket?.State is not WebSocketState.Open)
        {
            logger.LogWarning("Cannot send {method}: socket for shelly {deviceId} is {state}, dropping it from the cache",
                method, deviceId, cacheItem.WebSocket?.State.ToString() ?? "missing");
            cache.Cache.TryRemove(deviceId, out _);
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
        var shelly = cache.Cache.Values.FirstOrDefault(x => x.Shelly.Switches.Any(x => x.ActuatorId == evnt.DestinationId));
        if (shelly is null)
        {
            // Spell out what the service actually holds - the answer to "is it initialized" is the
            // difference between an empty list here and a list that just does not contain the id.
            var known = cache.Cache.Values
                .SelectMany(device => device.Shelly.Switches
                    .Select(sw => $"{device.ShellyId}/SW-{sw.ShellyId}={sw.ActuatorId}"))
                .ToList();

            logger.LogWarning("Target actuator not found. ID: {id}. Cached devices: {deviceCount}, known actuators: {known}",
                evnt.DestinationId, cache.Cache.Count, known.Count == 0 ? "(none)" : string.Join(", ", known));
            return;
        }

        var target = shelly.Shelly.Switches.First(x => x.ActuatorId == evnt.DestinationId);

        if (shelly.IsCover)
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

    private const int CoverUpChannel = 0;
    private const int CoverDownChannel = 1;

    private const string IoTypeMetadata = "IOType";
    private const string CoverDownMetadata = Constants.Metadatas.CoverDown;
    private static readonly TimeSpan MetadataSyncRetry = TimeSpan.FromMinutes(1);
    private static readonly TimeSpan MetadataSyncTimeout = TimeSpan.FromSeconds(10);

    /// <summary>
    /// Shapes the 2PM's actuators after the mode it runs in, through the same metadata a person would set by hand:
    /// in cover mode SW-0 gets IOType "Cover" and CoverDown = SW-1, so the UI shows one up/stop/down control. Back in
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
            }
            else if (ioType == "Cover")
            {
                toSend.Add(new(up, new MetadataServiceConnector { MetadataName = IoTypeMetadata, StringValue = "Binary", MinVal = 0, MaxVal = 100 }));
            }

            if (toSend.Count > 0 && !await connectorService.SendMetadataForActuator(toSend, timeout.Token))
            {
                logger.LogWarning("Shelly {id}: actuator metadata for {mode} mode were not fully written{hint}", shelly.ShellyId,
                    isCover ? "cover" : "switch", isCover ? " - does the CoverDown metadata type exist and is it exclusive?" : "");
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

    private static float? CalculatePower(float? aenergy)
    {
        return aenergy * 60 / 1000;
    }
}
