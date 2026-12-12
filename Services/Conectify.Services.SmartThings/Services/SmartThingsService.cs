using Conectify.Database;
using Conectify.Database.Models.SmartThings;
using Conectify.Database.Models.Values;
using Conectify.Services.Library;
using Conectify.Services.SmartThings.Models;
using Conectify.Shared.Library;
using Conectify.Shared.Library.Models;
using Conectify.Shared.Library.Models.Websocket;
using Conectify.Shared.Services;
using Microsoft.EntityFrameworkCore;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;

namespace Conectify.Services.SmartThings.Services;

/// <summary>
/// Bridges SmartThings and Conectify: registers the SmartThings devices with their temperature,
/// humidity and switch capabilities as sensors, reports their values, and turns a switch on or off
/// when Conectify sends an Action to it.
/// </summary>
public class SmartThingsService(HttpClient httpClient, SmartThingsConfiguration smartThingsConfiguration, IServicesWebsocketClient websocket, IConnectorService connectorService, SmartThingsAuthService smartThingsAuthService, ConectifyDb context, ILogger<SmartThingsService> logger)
{
    /// <summary>The SmartThings API; the HttpClient of this service is registered with it as BaseAddress.</summary>
    public static readonly Uri ApiAddress = new("https://api.smartthings.com/v1/");

    public const string SwitchCapability = "switch";
    private const string TemperatureCapability = "temperatureMeasurement";
    private const string HumidityCapability = "relativeHumidityMeasurement";
    private static readonly string[] SupportedCapabilities = [TemperatureCapability, HumidityCapability, SwitchCapability];

    private static readonly JsonSerializerOptions JsonOptions = new() { PropertyNameCaseInsensitive = true };

    private async Task<HttpResponseMessage> SendAsync(HttpMethod method, string url, HttpContent? content, CancellationToken cancellationToken)
    {
        var accessToken = await smartThingsAuthService.GetAccessTokenAsync(smartThingsConfiguration.ClientId, smartThingsConfiguration.ClientSecret);
        using var request = new HttpRequestMessage(method, url) { Content = content };
        request.Headers.Authorization = new AuthenticationHeaderValue(scheme: "Bearer", accessToken);
        return await httpClient.SendAsync(request, cancellationToken);
    }

    public async Task RegisterAllDevices(CancellationToken cancellationToken)
    {
        using var response = await SendAsync(HttpMethod.Get, "devices", null, cancellationToken);
        response.EnsureSuccessStatusCode();

        var json = await response.Content.ReadAsStringAsync(cancellationToken);
        var devices = JsonSerializer.Deserialize<SmartThingsDeviceResponse>(json, JsonOptions);

        foreach (var device in devices?.Items ?? [])
        {
            var label = string.IsNullOrWhiteSpace(device.Label) ? device.Name : device.Label;
            var conectifyDevice = new ApiDevice()
            {
                Id = device.DeviceId,
                Name = label,
                // The device has no address of its own here; this is the service that reaches it.
                IPAdress = smartThingsConfiguration.ExternalAddress,
                MacAdress = WebFunctions.GetMacAdress(),
            };

            List<ApiSensor> sensors = [];
            foreach (string capability in SupportedCapabilities)
            {
                var sensor = await GenerateSensor(device, capability, cancellationToken);
                if (sensor != null)
                {
                    sensors.Add(sensor);
                }
            }

            // The switch is driven by this service, so its actuator belongs to the service's own device.
            // The server delivers an Action to whoever owns the actuator - registered under the SmartThings
            // device, which has no connection of its own, the commands went nowhere.
            List<ApiActuator> actuators = sensors
                .Where(x => x.Name == SwitchCapability)
                .Select(x => new ApiActuator()
                {
                    Id = x.Id,
                    Name = $"{label} switch",
                    SensorId = x.Id,
                    SourceDeviceId = smartThingsConfiguration.DeviceId,
                })
                .ToList();

            await connectorService.RegisterDevice(conectifyDevice, sensors, actuators, cancellationToken);
        }
    }

    public async Task RefreshAllCapabilities(CancellationToken ct)
    {
        var allCapabilities = await context.SmartThings.AsNoTracking().ToListAsync(ct);

        foreach (var capability in allCapabilities)
        {
            try
            {
                var result = await RequestCapability(capability, ct);

                if (result != null)
                {
                    await websocket.SendMessageAsync(result, ct);
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // One device that answers nonsense must not keep the others from being refreshed.
                logger.LogWarning(ex, "Refreshing {Capability} of device {DeviceId} failed", capability.Capability, capability.DeviceId);
            }
        }
    }

    /// <summary>
    /// Turns a SmartThings switch on (any non-zero value) or off (0) when the event is an Action for one
    /// of the switches this service registered. Anything else is not for SmartThings and is ignored.
    /// </summary>
    /// <returns>True when SmartThings took the command.</returns>
    public async Task<bool> HandleActionAsync(Event evnt, CancellationToken ct)
    {
        if (evnt.Type != Constants.Events.Action || evnt.DestinationId is not Guid actuatorId)
        {
            return false;
        }

        var capability = await context.SmartThings.AsNoTracking()
            .FirstOrDefaultAsync(x => x.Id == actuatorId && x.Capability == SwitchCapability, ct);
        if (capability is null)
        {
            logger.LogWarning("Action {EventId} is for {ActuatorId}, which is not a SmartThings switch", evnt.Id, actuatorId);
            return false;
        }

        var state = evnt.NumericValue is float value && value != 0 ? "on" : "off";
        var command = new
        {
            commands = new[] { new { component = "main", capability = SwitchCapability, command = state } },
        };

        using var response = await SendAsync(HttpMethod.Post, $"devices/{capability.DeviceId}/commands", JsonContent.Create(command), ct);
        if (!response.IsSuccessStatusCode)
        {
            logger.LogWarning("SmartThings refused to switch device {DeviceId} {State}: {StatusCode} - {Body}",
                capability.DeviceId, state, response.StatusCode, await response.Content.ReadAsStringAsync(ct));
            return false;
        }

        // Shown right away instead of after the next refresh - which reads the real state a minute later anyway.
        await websocket.SendMessageAsync(SwitchEvent(capability, state, DateTimeOffset.UtcNow), ct);
        return true;
    }

    public async Task<WebsocketEvent?> RequestCapability(SmartThing capability, CancellationToken cancellationToken)
    {
        var url = $"devices/{capability.DeviceId}/components/main/capabilities/{capability.Capability}/status";
        using var response = await SendAsync(HttpMethod.Get, url, null, cancellationToken);

        if (!response.IsSuccessStatusCode)
        {
            logger.LogWarning("SmartThings refused {Capability} of device {DeviceId}: {StatusCode} - {Body}",
                capability.Capability, capability.DeviceId, response.StatusCode, await response.Content.ReadAsStringAsync(cancellationToken));
            return null;
        }

        var json = await response.Content.ReadAsStringAsync(cancellationToken);

        return capability.Capability switch
        {
            TemperatureCapability => DecodeTemperature(json, capability),
            HumidityCapability => DecodeHumidity(json, capability),
            SwitchCapability => DecodeSwitch(json, capability),
            _ => null,
        };
    }

    private static WebsocketEvent SwitchEvent(SmartThing capability, string state, DateTimeOffset timestamp) => new()
    {
        SourceId = capability.Id,
        Name = "Status",
        Type = Constants.Events.Value,
        NumericValue = state == "on" ? 1 : 0,
        StringValue = state,
        Unit = "",
        TimeCreated = timestamp.ToUnixTimeMilliseconds()
    };

    private static WebsocketEvent DecodeSwitch(string json, SmartThing capability)
    {
        var @switch = JsonSerializer.Deserialize<SmartThingsSwitchResponse>(json, JsonOptions) ?? throw new Exception("Switch is null");

        return SwitchEvent(capability, @switch.@switch.value, @switch.@switch.timestamp);
    }

    private static WebsocketEvent DecodeHumidity(string json, SmartThing capability)
    {
        var humidity = JsonSerializer.Deserialize<SmartThingsHumidityResponse>(json, JsonOptions) ?? throw new Exception("Humidity is null");

        return new WebsocketEvent()
        {
            SourceId = capability.Id,
            Name = "Humidity",
            Type = Constants.Events.Value,
            NumericValue = humidity.humidity.value,
            Unit = humidity.humidity.unit,
            TimeCreated = humidity.humidity.timestamp.ToUnixTimeMilliseconds()
        };
    }

    private static WebsocketEvent DecodeTemperature(string json, SmartThing capability)
    {
        var temperature = JsonSerializer.Deserialize<SmartThingsTemperatureResponse>(json, JsonOptions) ?? throw new Exception("Temperature is null");

        return new WebsocketEvent()
        {
            SourceId = capability.Id,
            Name = "Temperature",
            Type = Constants.Events.Value,
            NumericValue = temperature.temperature.value,
            Unit = temperature.temperature.unit,
            TimeCreated = temperature.temperature.timestamp.ToUnixTimeMilliseconds()
        };
    }

    private async Task<ApiSensor?> GenerateSensor(SmartThingsDevice device, string capability, CancellationToken cancellationToken)
    {
        if (device.Components.SelectMany(x => x.Capabilities.Select(x => x.Id)).Contains(capability))
        {
            var existingCapability = await GetCapability(capability, device.DeviceId, cancellationToken);

            var sensor = new ApiSensor()
            {
                Id = existingCapability ?? Guid.NewGuid(),
                Name = capability,
                SourceDeviceId = device.DeviceId,
            };

            await SaveCapability(sensor, cancellationToken);

            return sensor;
        }

        return null;
    }

    private async Task SaveCapability(ApiSensor sensor, CancellationToken cancellationToken)
    {
        var capability = await context.SmartThings.FirstOrDefaultAsync(x => x.Id == sensor.Id, cancellationToken: cancellationToken);
        if (capability == null)
        {
            await context.SmartThings.AddAsync(new SmartThing { Id = sensor.Id, Capability = sensor.Name, DeviceId = sensor.SourceDeviceId }, cancellationToken);
        }
        else
        {
            capability.Capability = sensor.Name;
            capability.DeviceId = sensor.SourceDeviceId;
        }
        await context.SaveChangesAsync(cancellationToken);
    }

    private async Task<Guid?> GetCapability(string capability, Guid deviceId, CancellationToken ct)
    {
        var result = await context.SmartThings.AsNoTracking().FirstOrDefaultAsync(x => x.Capability == capability && x.DeviceId == deviceId, cancellationToken: ct);

        return result?.Id;
    }
}
