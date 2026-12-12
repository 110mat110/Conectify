using System.Collections.Concurrent;
using System.Text;
using System.Text.Json;
using Conectify.Services.Library;
using Conectify.Services.MQTTTasker.Models;
using Conectify.Shared.Library;
using Conectify.Shared.Library.Models;
using Conectify.Shared.Library.Models.Websocket;
using MQTTnet;
using MQTTnet.Client;
using Newtonsoft.Json;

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
    private readonly Configuration configuration;
    private readonly IConnectorService connectorService;
    private readonly IServicesWebsocketClient websocketClient;
    private readonly ILogger<MqttService> logger;
    // Filled from the MQTT thread, read for every message.
    private readonly ConcurrentDictionary<string, Guid> knownDevices = new();

    public MqttService(Configuration configuration, IConnectorService connectorService, IServicesWebsocketClient websocketClient, ILogger<MqttService> logger)
    {
        // Fields first: the handlers below use them as soon as the client connects.
        this.configuration = configuration;
        this.connectorService = connectorService;
        this.websocketClient = websocketClient;
        this.logger = logger;

        client = new MqttFactory().CreateMqttClient();
        options = new MqttClientOptionsBuilder()
            .WithClientId("ZigbeeWebApi")
            .WithTcpServer(configuration.Broker, 1883)
            .Build();

        client.ConnectedAsync += OnConnectedAsync;
        client.ApplicationMessageReceivedAsync += OnMessageReceivedAsync;
    }

    private async Task OnConnectedAsync(MqttClientConnectedEventArgs e)
    {
        await client.SubscribeAsync(TopicPrefix + "#");
        logger.LogInformation("Subscribed to {Topic}#", TopicPrefix);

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

        if (knownDevices.TryGetValue(deviceName, out Guid id))
        {
            await SendValueFromDoorSensor(id, payload);
        }
        else
        {
            logger.LogDebug("DecodeIncomingValue: unknown device name={DeviceName}", deviceName);
        }
    }

    private async Task SendValueFromDoorSensor(Guid id, string payload)
    {
        var value = JsonConvert.DeserializeObject<IkeaDoorSensorValue>(payload);

        if (value is not null)
        {
            logger.LogInformation("SendValueFromDoorSensor: sensorId={SensorId} contact={Contact}", id, value.contact);
            await websocketClient.SendMessageAsync(new WebsocketEvent()
            {
                Name = "Doors",
                NumericValue = value.contact ? 1 : 0,
                StringValue = value.contact ? "Closed" : "Open",
                TimeCreated = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
                Type = Constants.Events.Value,
                SourceId = id
            });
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
                var id = GetGuidFromID(device.Name);
                string? name = device.Value.GetProperty("friendly_name").GetString();
                if (name is null) continue;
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
