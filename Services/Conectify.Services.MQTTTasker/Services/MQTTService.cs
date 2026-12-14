using System.Collections.Concurrent;
using System.Text;
using System.Text.Json;
using Conectify.Services.Library;
using Conectify.Shared.Library;
using Conectify.Shared.Library.Models;
using Conectify.Shared.Library.Models.Websocket;
using MQTTnet;
using MQTTnet.Client;

namespace Conectify.Services.MQTTTasker.Services;

/// <summary>
/// Bridges zigbee2mqtt to Conectify. Connects (and reconnects) from <see cref="ExecuteAsync"/> - connecting in the
/// constructor crashed the service whenever the broker was down at start.
/// </summary>
public class MqttService : BackgroundService
{
    private const string TopicPrefix = "zigbee2mqtt/";

    private readonly IMqttClient client;
    private readonly MqttClientOptions options;
    private readonly string clientId;
    private readonly Configuration configuration;
    private readonly IConnectorService connectorService;
    private readonly IServicesWebsocketClient websocketClient;
    private readonly ILogger<MqttService> logger;
    // Filled from the MQTT thread, read for every message.
    private readonly ConcurrentDictionary<string, Guid> knownDevices = new();
    // friendly_name -> IEEE address of every device the bridge reported (bridge/info, bridge/devices). A device that
    // is not known yet gets registered from it, under the same id it always had.
    private readonly ConcurrentDictionary<string, string> ieeeByName = new();
    // Names that could not be resolved to a device, so each is looked up on the server and warned about once.
    private readonly ConcurrentDictionary<string, byte> unresolvedDevices = new();
    private static readonly TimeSpan ServerLookupTimeout = TimeSpan.FromSeconds(10);

    public MqttService(Configuration configuration, IConnectorService connectorService, IServicesWebsocketClient websocketClient, ILogger<MqttService> logger)
    {
        // Fields first: the handlers below use them as soon as the client connects.
        this.configuration = configuration;
        this.connectorService = connectorService;
        this.websocketClient = websocketClient;
        this.logger = logger;

        // The broker keeps one connection per client id and drops the older one when another connects with it. Under
        // the fixed "ZigbeeWebApi" a second running copy (a debug run, a forgotten container) made the two throw each
        // other off every second, and messages went to whichever was connected. Bound to the device id, only a copy
        // of this very service can collide - and the disconnect log below shows it.
        clientId = $"Conectify-MQTT-{configuration.DeviceId}";
        client = new MqttFactory().CreateMqttClient();
        options = new MqttClientOptionsBuilder()
            .WithClientId(clientId)
            .WithTcpServer(configuration.Broker, 1883)
            .Build();

        client.ConnectedAsync += OnConnectedAsync;
        client.DisconnectedAsync += OnDisconnectedAsync;
        client.ApplicationMessageReceivedAsync += OnMessageReceivedAsync;
    }

    private Task OnDisconnectedAsync(MqttClientDisconnectedEventArgs e)
    {
        // A failed connect attempt is reported by ExecuteAsync already; this is a connection that was up and went down.
        if (e.ClientWasConnected)
        {
            logger.LogWarning("Disconnected from MQTT broker {Broker} as {ClientId}: {Reason} {Error}",
                configuration.Broker, clientId, e.Reason, e.Exception?.Message);
        }
        return Task.CompletedTask;
    }

    private async Task OnConnectedAsync(MqttClientConnectedEventArgs e)
    {
        await client.SubscribeAsync(TopicPrefix + "#");
        logger.LogInformation("Connected to MQTT broker {Broker} as {ClientId}, subscribed to {Topic}#", configuration.Broker, clientId, TopicPrefix);

        // Ask the bridge for its devices again after every (re)connect.
        var query = new MqttApplicationMessageBuilder()
            .WithTopic(TopicPrefix + "bridge/query")
            .WithPayload("{\"what\": \"devices\"}")
            .Build();
        await client.PublishAsync(query);
    }

    private async Task OnMessageReceivedAsync(MqttApplicationMessageReceivedEventArgs e)
    {
        var topic = e.ApplicationMessage.Topic;
        try
        {
            var payload = Encoding.UTF8.GetString(e.ApplicationMessage.Payload);
            logger.LogInformation("[{Topic}] {Payload}", topic, payload);

            await DecompileMessageAsync(topic, payload);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Could not process MQTT message from {Topic}", topic);
        }
    }

    private async Task DecompileMessageAsync(string topic, string payload)
    {
        if (topic == TopicPrefix + "bridge/info")
        {
            await RegisterAllDevices(payload);
        }
        else if (topic == TopicPrefix + "bridge/devices")
        {
            LearnDevices(payload);
        }
        else
        {
            await DecodeIncomingValueAsync(topic, payload);
        }
    }

    private async Task DecodeIncomingValueAsync(string topic, string payload)
    {
        if (!topic.StartsWith(TopicPrefix))
            return;

        string deviceName = topic[TopicPrefix.Length..];

        // The bridge's own topics (state, logging, the query sent on connect) are not devices.
        if (deviceName.StartsWith("bridge/"))
            return;

        var id = await ResolveDeviceAsync(deviceName);
        if (id is not null)
        {
            await SendValueFromDoorSensor(id.Value, deviceName, payload);
        }
    }

    /// <summary>
    /// The sensor id of the device; a device that is not known yet is registered first. Null when the name is not a
    /// device or its id cannot be found out - an id made up without the IEEE address would be a second sensor for it.
    /// </summary>
    private async Task<Guid?> ResolveDeviceAsync(string deviceName)
    {
        if (knownDevices.TryGetValue(deviceName, out var id))
            return id;

        if (ieeeByName.TryGetValue(deviceName, out var ieee))
        {
            id = GetGuidFromID(ieee);
            await RegisterDeviceAsync(deviceName, id);
            return id;
        }

        // "<device>/availability", "<device>/set" and the like are not devices of their own.
        if (IsSubTopicOfDevice(deviceName) || !unresolvedDevices.TryAdd(deviceName, 0))
            return null;

        // The bridge did not report it - its retained bridge/info and bridge/devices are gone, for one, after a broker
        // restart without persistence. The server still knows the sensors registered earlier.
        try
        {
            using var timeout = new CancellationTokenSource(ServerLookupTimeout);
            foreach (var sensor in await connectorService.LoadSensorsPerDevice(configuration.DeviceId, timeout.Token))
            {
                if (!string.IsNullOrEmpty(sensor.Name))
                    knownDevices.TryAdd(sensor.Name, sensor.Id);
            }
        }
        catch (Exception ex)
        {
            // Asked again with the next message of it.
            unresolvedDevices.TryRemove(deviceName, out _);
            logger.LogWarning("ResolveDevice: could not load sensors from the server to find '{DeviceName}': {Error}", deviceName, ex.Message);
            return null;
        }

        if (knownDevices.TryGetValue(deviceName, out id))
        {
            unresolvedDevices.TryRemove(deviceName, out _);
            logger.LogInformation("ResolveDevice: '{DeviceName}' found on the server as sensor {SensorId}", deviceName, id);
            return id;
        }

        logger.LogWarning("ResolveDevice: '{DeviceName}' is neither a device the bridge reported nor a sensor on the server, its values are not sent. Known: {KnownDevices}",
            deviceName, string.Join(", ", knownDevices.Keys));
        return null;
    }

    private async Task RegisterDeviceAsync(string deviceName, Guid id)
    {
        try
        {
            await connectorService.RegisterSensors([new ApiSensor() { Id = id, Name = deviceName, SourceDeviceId = configuration.DeviceId }]);
            knownDevices[deviceName] = id;
            logger.LogInformation("RegisterDevice: registered Zigbee device '{DeviceName}' as sensor {SensorId}", deviceName, id);
        }
        catch (Exception ex)
        {
            // The value still goes out - the server takes it as one of an unknown sensor - and the next one tries again.
            logger.LogWarning("RegisterDevice: could not register Zigbee device '{DeviceName}': {Error}", deviceName, ex.Message);
        }
    }

    private bool IsSubTopicOfDevice(string name)
    {
        for (var i = name.IndexOf('/'); i > 0; i = name.IndexOf('/', i + 1))
        {
            var prefix = name[..i];
            if (knownDevices.ContainsKey(prefix) || ieeeByName.ContainsKey(prefix))
                return true;
        }
        return false;
    }

    private async Task SendValueFromDoorSensor(Guid id, string deviceName, string payload)
    {
        // Only "contact" is read. The whole state used to be deserialized into a fixed model, and anything else
        // zigbee2mqtt put there that did not fit it (a null battery or version, a fractional number) threw and took
        // the contact with it.
        using var doc = JsonDocument.Parse(payload);
        if (doc.RootElement.ValueKind != JsonValueKind.Object
            || !doc.RootElement.TryGetProperty("contact", out var contactElement)
            || contactElement.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
        {
            // Not a door sensor, or a message without the contact state: it used to be sent as "Open".
            logger.LogDebug("SendValueFromDoorSensor: no contact state from {DeviceName}", deviceName);
            return;
        }

        var contact = contactElement.GetBoolean();
        logger.LogInformation("SendValueFromDoorSensor: sensorId={SensorId} contact={Contact}", id, contact);
        var sent = await websocketClient.SendMessageAsync(new WebsocketEvent()
        {
            Name = "Doors",
            NumericValue = contact ? 1 : 0,
            StringValue = contact ? "Closed" : "Open",
            TimeCreated = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
            Type = Constants.Events.Value,
            SourceId = id
        });

        if (!sent)
        {
            logger.LogWarning("SendValueFromDoorSensor: the value of {DeviceName} did not reach the server", deviceName);
        }
    }

    private async Task RegisterAllDevices(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;

        List<ApiSensor> sensors = [];
        if (root.TryGetProperty("config", out var configObj) &&
            configObj.TryGetProperty("devices", out var devicesObj))
        {
            foreach (var device in devicesObj.EnumerateObject())
            {
                // One entry without a name must not throw away the whole list.
                if (GetString(device.Value, "friendly_name") is not { } name)
                {
                    continue;
                }

                ieeeByName[name] = device.Name;
                var id = GetGuidFromID(device.Name);
                sensors.Add(new ApiSensor()
                {
                    Id = id,
                    Name = name,
                    SourceDeviceId = configuration.DeviceId,
                });

                knownDevices.TryAdd(name, id);
            }
            logger.LogInformation("RegisterAllDevices: registering {Count} Zigbee device(s)", sensors.Count);
            await connectorService.RegisterSensors(sensors);
        }
        else
        {
            logger.LogWarning("RegisterAllDevices: could not find devices in bridge/info payload");
        }
    }

    /// <summary>
    /// Learns the IEEE address of every device from the bridge's device list. Registered they are when they send a
    /// value (bridge/info registers them all already).
    /// </summary>
    private void LearnDevices(string json)
    {
        using var doc = JsonDocument.Parse(json);
        if (doc.RootElement.ValueKind != JsonValueKind.Array)
        {
            logger.LogWarning("LearnDevices: bridge/devices payload is not a list of devices");
            return;
        }

        foreach (var device in doc.RootElement.EnumerateArray())
        {
            if (GetString(device, "type") == "Coordinator")
                continue;

            if (GetString(device, "ieee_address") is { } ieee && GetString(device, "friendly_name") is { } name)
            {
                ieeeByName[name] = ieee;
            }
        }
        logger.LogInformation("LearnDevices: the bridge reports {Count} device(s)", ieeeByName.Count);
    }

    private static string? GetString(JsonElement element, string property) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;

    private static Guid GetGuidFromID(string zigBeeId)
    {
        // Remove "0x" prefix
        string hex = zigBeeId.StartsWith("0x") ? zigBeeId[2..] : zigBeeId;

        // Repeat it twice to make 32 characters
        string hexForGuid = hex + hex;

        // Parse as GUID
        return Guid.ParseExact(hexForGuid, "N");
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            if (!client.IsConnected)
            {
                try
                {
                    await client.ConnectAsync(options, stoppingToken);
                }
                catch (Exception ex) when (!stoppingToken.IsCancellationRequested)
                {
                    logger.LogError("MQTT connect error: {Message}", ex.Message);
                    await Task.Delay(5000, stoppingToken);
                }
            }

            await Task.Delay(1000, stoppingToken);
        }
    }
}
