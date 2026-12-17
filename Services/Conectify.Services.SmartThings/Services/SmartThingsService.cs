using Conectify.Database;
using Conectify.Database.Models.SmartThings;
using Conectify.Database.Models.Values;
using Conectify.Services.Library;
using Conectify.Services.SmartThings.Models;
using Conectify.Shared.Library;
using Conectify.Shared.Library.Models;
using Conectify.Shared.Library.Models.Services;
using Conectify.Shared.Library.Models.Websocket;
using Conectify.Shared.Services;
using Microsoft.EntityFrameworkCore;
using System.Globalization;
using System.Text;
using System.Text.Json;

namespace Conectify.Services.SmartThings.Services;

/// <summary>
/// Bridges the local SmartThings bridge sidecar and Conectify: registers each air conditioner with
/// its temperature, humidity, mode, power and target-temperature capabilities, reports their values,
/// and sends power / setpoint commands to the bridge when Conectify sends an Action.
///
/// No Samsung cloud and no paid API: the bridge (Conectify.Services.SmartThings.Bridge) talks to the
/// units over CoAP-DTLS on the LAN, and this service only speaks its small local HTTP contract.
/// </summary>
public class SmartThingsService(HttpClient httpClient, SmartThingsConfiguration smartThingsConfiguration, IServicesWebsocketClient websocket, IConnectorService connectorService, ConectifyDb context, ILogger<SmartThingsService> logger)
{
    // Capability names: these double as the bridge command names (power, target_temperature) and the
    // SmartThing.Capability stored per Conectify sensor/actuator id.
    public const string PowerCapability = "power";
    public const string TargetTemperatureCapability = "target_temperature";
    private const string CurrentTemperatureCapability = "current_temperature";
    private const string HumidityCapability = "humidity";
    private const string HvacModeCapability = "hvac_mode";

    private const string IoTypeMetadata = "IOType";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        PropertyNameCaseInsensitive = true,
    };

    private async Task<List<BridgeDeviceState>> GetDevices(CancellationToken ct)
    {
        using var response = await httpClient.GetAsync("devices", ct);
        response.EnsureSuccessStatusCode();
        var json = await response.Content.ReadAsStringAsync(ct);
        return JsonSerializer.Deserialize<List<BridgeDeviceState>>(json, JsonOptions) ?? [];
    }

    // -- UI appliance management --------------------------------------------
    // The air conditioners are configured here, through the bridge, not in any file or env var.
    // The bridge keeps the list; these call its /appliances contract. No Samsung cloud, no DB.

    /// <summary>Live view of the air conditioners the bridge is configured with.</summary>
    public async Task<List<BridgeAppliance>> ListAppliancesAsync(CancellationToken ct)
    {
        using var response = await httpClient.GetAsync("appliances", ct);
        response.EnsureSuccessStatusCode();
        var json = await response.Content.ReadAsStringAsync(ct);
        return JsonSerializer.Deserialize<List<BridgeAppliance>>(json, JsonOptions) ?? [];
    }

    /// <summary>The live device states (sensor/actuator values), for the UI to show alongside the list.</summary>
    public Task<List<BridgeDeviceState>> GetDeviceStatesAsync(CancellationToken ct) => GetDevices(ct);

    /// <summary>
    /// Adds an air conditioner by its LAN address. The bridge starts talking to it immediately;
    /// the service registers it with Conectify on its next refresh, once the unit reports its id.
    /// </summary>
    public async Task<BridgeAppliance> AddApplianceAsync(string ip, string? name, CancellationToken ct)
    {
        var payload = JsonSerializer.Serialize(new { ip, name = name ?? string.Empty }, JsonOptions);
        using var content = new StringContent(payload, Encoding.UTF8, "application/json");
        using var response = await httpClient.PostAsync("appliances", content, ct);
        var body = await response.Content.ReadAsStringAsync(ct);
        if (!response.IsSuccessStatusCode)
        {
            throw new InvalidOperationException($"Bridge refused the appliance ({(int)response.StatusCode}): {body}");
        }
        return JsonSerializer.Deserialize<BridgeAppliance>(body, JsonOptions)
            ?? throw new InvalidOperationException("Bridge returned an empty appliance.");
    }

    /// <summary>Removes an air conditioner from the bridge (stops its session). Its Conectify device stays.</summary>
    public async Task RemoveApplianceAsync(string id, CancellationToken ct)
    {
        using var response = await httpClient.DeleteAsync($"appliances/{Uri.EscapeDataString(id)}", ct);
        if (response.StatusCode != System.Net.HttpStatusCode.NotFound)
        {
            response.EnsureSuccessStatusCode();
        }
    }

    public async Task RegisterAllDevices(CancellationToken cancellationToken)
    {
        foreach (var state in await GetDevices(cancellationToken))
        {
            if (!Guid.TryParse(state.Di, out var deviceId))
            {
                logger.LogWarning("Bridge device id '{Di}' is not a GUID, skipping", state.Di);
                continue;
            }

            var conectifyDevice = new ApiDevice()
            {
                Id = deviceId,
                Name = string.IsNullOrWhiteSpace(state.Name) ? "SmartThings AC" : state.Name,
                // The AC has no address of its own here; this is the service that reaches it.
                IPAdress = smartThingsConfiguration.ExternalAddress,
                MacAdress = WebFunctions.GetMacAdress(),
            };

            List<ApiSensor> sensors = [];
            List<ApiActuator> actuators = [];
            List<Tuple<Guid, MetadataServiceConnector>> metadata = [];

            // Read-only sensors.
            sensors.Add(await Sensor(deviceId, CurrentTemperatureCapability, cancellationToken));
            sensors.Add(await Sensor(deviceId, HvacModeCapability, cancellationToken));
            if (state.Humidity.HasValue)
            {
                sensors.Add(await Sensor(deviceId, HumidityCapability, cancellationToken));
            }

            // Power: sensor + Binary actuator (owned by this service so the server routes the Action here).
            var powerId = await CapabilityId(deviceId, PowerCapability, cancellationToken);
            sensors.Add(new ApiSensor { Id = powerId, Name = $"{conectifyDevice.Name} power", SourceDeviceId = deviceId });
            actuators.Add(new ApiActuator { Id = powerId, SensorId = powerId, Name = $"{conectifyDevice.Name} power", SourceDeviceId = smartThingsConfiguration.DeviceId });
            metadata.Add(new(powerId, new MetadataServiceConnector { MetadataName = IoTypeMetadata, StringValue = "Binary", MinVal = 0, MaxVal = 1 }));

            // Target temperature: sensor + Linear actuator with the unit's own range.
            var targetId = await CapabilityId(deviceId, TargetTemperatureCapability, cancellationToken);
            sensors.Add(new ApiSensor { Id = targetId, Name = $"{conectifyDevice.Name} target", SourceDeviceId = deviceId });
            actuators.Add(new ApiActuator { Id = targetId, SensorId = targetId, Name = $"{conectifyDevice.Name} target", SourceDeviceId = smartThingsConfiguration.DeviceId });
            metadata.Add(new(targetId, new MetadataServiceConnector
            {
                MetadataName = IoTypeMetadata,
                StringValue = "Linear",
                MinVal = state.MinTemperature ?? 16,
                MaxVal = state.MaxTemperature ?? 30,
            }));

            await connectorService.RegisterDevice(conectifyDevice, sensors, actuators, cancellationToken);
            await connectorService.SendMetadataForActuator(metadata, cancellationToken);
        }
    }

    public async Task RefreshAllCapabilities(CancellationToken ct)
    {
        List<BridgeDeviceState> devices;
        try
        {
            devices = await GetDevices(ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "Could not read devices from the SmartThings bridge");
            return;
        }

        var byId = devices
            .Where(d => Guid.TryParse(d.Di, out _))
            .ToDictionary(d => Guid.Parse(d.Di));

        var rows = await context.SmartThings.AsNoTracking().ToListAsync(ct);
        foreach (var row in rows)
        {
            if (!byId.TryGetValue(row.DeviceId, out var state))
            {
                continue;
            }

            var evnt = ValueEvent(row, state);
            if (evnt != null)
            {
                await websocket.SendMessageAsync(evnt, ct);
            }
        }
    }

    /// <summary>
    /// Sends a power on/off (non-zero = on) or a target-temperature command to the bridge when the event
    /// is an Action for one of the actuators this service registered. Anything else is ignored.
    /// </summary>
    /// <returns>True when the bridge accepted the command.</returns>
    public async Task<bool> HandleActionAsync(Event evnt, CancellationToken ct)
    {
        if (evnt.Type != Constants.Events.Action || evnt.DestinationId is not Guid actuatorId)
        {
            return false;
        }

        var row = await context.SmartThings.AsNoTracking().FirstOrDefaultAsync(
            x => x.Id == actuatorId && (x.Capability == PowerCapability || x.Capability == TargetTemperatureCapability), ct);
        if (row is null)
        {
            logger.LogWarning("Action {EventId} is for {ActuatorId}, which is not a SmartThings actuator", evnt.Id, actuatorId);
            return false;
        }

        string body;
        WebsocketEvent optimistic;
        if (row.Capability == PowerCapability)
        {
            var state = evnt.NumericValue is float value && value != 0 ? "on" : "off";
            body = state;
            optimistic = ValueFor(row.Id, "Power", state == "on" ? 1 : 0, state, "");
        }
        else
        {
            if (evnt.NumericValue is not float target)
            {
                logger.LogWarning("Action {EventId} for the target temperature carried no value", evnt.Id);
                return false;
            }
            body = target.ToString(CultureInfo.InvariantCulture);
            optimistic = ValueFor(row.Id, "Target", target, "", "");
        }

        var url = $"devices/{row.DeviceId}/cmd/{row.Capability}";
        using var content = new StringContent(body, Encoding.UTF8, "text/plain");
        using var response = await httpClient.PostAsync(url, content, ct);
        if (!response.IsSuccessStatusCode)
        {
            logger.LogWarning("Bridge refused {Capability} for {DeviceId} = {Body}: {StatusCode} - {Response}",
                row.Capability, row.DeviceId, body, response.StatusCode, await response.Content.ReadAsStringAsync(ct));
            return false;
        }

        // Shown right away instead of after the next refresh - which reads the real state a minute later anyway.
        await websocket.SendMessageAsync(optimistic, ct);
        return true;
    }

    private static WebsocketEvent? ValueEvent(SmartThing row, BridgeDeviceState state)
    {
        var unit = state.TemperatureUnit is { Length: > 0 } u ? $"°{u}" : "";
        return row.Capability switch
        {
            CurrentTemperatureCapability when state.CurrentTemperature is float t => ValueFor(row.Id, "Temperature", t, "", unit),
            TargetTemperatureCapability when state.TargetTemperature is float t => ValueFor(row.Id, "Target", t, "", unit),
            HumidityCapability when state.Humidity is float h => ValueFor(row.Id, "Humidity", h, "", "%"),
            PowerCapability when state.Power is { Length: > 0 } p => ValueFor(row.Id, "Power", p == "on" ? 1 : 0, p, ""),
            HvacModeCapability when state.HvacMode is { Length: > 0 } m => ValueFor(row.Id, "Mode", null, m, ""),
            _ => null,
        };
    }

    private static WebsocketEvent ValueFor(Guid sourceId, string name, float? numeric, string stringValue, string unit) => new()
    {
        SourceId = sourceId,
        Name = name,
        Type = Constants.Events.Value,
        NumericValue = numeric,
        StringValue = stringValue,
        Unit = unit,
        TimeCreated = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
    };

    private async Task<ApiSensor> Sensor(Guid deviceId, string capability, CancellationToken ct)
    {
        var id = await CapabilityId(deviceId, capability, ct);
        return new ApiSensor { Id = id, Name = capability, SourceDeviceId = deviceId };
    }

    /// <summary>The stable Conectify id for one capability of one device, created on first sight and reused after.</summary>
    private async Task<Guid> CapabilityId(Guid deviceId, string capability, CancellationToken ct)
    {
        var existing = await context.SmartThings.FirstOrDefaultAsync(x => x.DeviceId == deviceId && x.Capability == capability, ct);
        if (existing != null)
        {
            return existing.Id;
        }

        var id = Guid.NewGuid();
        await context.SmartThings.AddAsync(new SmartThing { Id = id, DeviceId = deviceId, Capability = capability }, ct);
        await context.SaveChangesAsync(ct);
        return id;
    }
}
