using Conectify.Database;
using Conectify.Database.Models.SmartThings;
using Conectify.Database.Models.Values;
using Conectify.Services.Library;
using Conectify.Services.SmartThings.Local;
using Conectify.Services.SmartThings.Models;
using Conectify.Shared.Library;
using Conectify.Shared.Library.Models;
using Conectify.Shared.Library.Models.Services;
using Conectify.Shared.Library.Models.Websocket;
using Conectify.Shared.Services;
using Microsoft.EntityFrameworkCore;
using System.Globalization;

namespace Conectify.Services.SmartThings.Services;

/// <summary>
/// Connects the air conditioners to Conectify: registers each one with its temperature, humidity,
/// mode, power and target-temperature capabilities, reports their values, and passes the power /
/// setpoint Actions Conectify sends on to the unit.
///
/// No Samsung cloud and no paid API: <see cref="IApplianceManager"/> talks to the units over
/// CoAP-DTLS on the LAN.
/// </summary>
public class SmartThingsService(IApplianceManager appliances, SmartThingsConfiguration smartThingsConfiguration, IServicesWebsocketClient websocket, IConnectorService connectorService, ConectifyDb context, ILogger<SmartThingsService> logger)
{
    // Capability names: these double as the unit command names (power, target_temperature) and the
    // SmartThing.Capability stored per Conectify sensor/actuator id.
    public const string PowerCapability = "power";
    public const string TargetTemperatureCapability = "target_temperature";
    private const string CurrentTemperatureCapability = "current_temperature";
    private const string HumidityCapability = "humidity";
    private const string HvacModeCapability = "hvac_mode";

    private const string IoTypeMetadata = "IOType";

    public async Task RegisterAllDevices(CancellationToken cancellationToken)
    {
        foreach (var state in appliances.States())
        {
            await RegisterDevice(state, cancellationToken);
        }
    }

    /// <summary>Registers one air conditioner with Conectify; idempotent, the capability ids are kept in the database.</summary>
    public async Task RegisterDevice(AirConditionerState state, CancellationToken cancellationToken)
    {
        if (!Guid.TryParse(state.Di, out var deviceId))
        {
            logger.LogWarning("Device id '{Di}' is not a GUID, skipping", state.Di);
            return;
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

    /// <summary>Reports every capability of every connected unit (the periodic refresh).</summary>
    public async Task RefreshAllCapabilities(CancellationToken ct)
    {
        var byId = appliances.States()
            .Where(x => x.Online && Guid.TryParse(x.Di, out _))
            .ToDictionary(x => Guid.Parse(x.Di));
        if (byId.Count == 0)
        {
            return;
        }

        var rows = await context.SmartThings.AsNoTracking().ToListAsync(ct);
        foreach (var row in rows)
        {
            if (byId.TryGetValue(row.DeviceId, out var state))
            {
                await Report(row, state, ct);
            }
        }
    }

    /// <summary>Reports every capability of one unit, right after it changed.</summary>
    public async Task ReportState(AirConditionerState state, CancellationToken ct)
    {
        if (!state.Online || !Guid.TryParse(state.Di, out var deviceId))
        {
            return;
        }

        var rows = await context.SmartThings.AsNoTracking().Where(x => x.DeviceId == deviceId).ToListAsync(ct);
        foreach (var row in rows)
        {
            await Report(row, state, ct);
        }
    }

    /// <summary>
    /// Sends a power on/off (non-zero = on) or a target-temperature command to the unit when the event
    /// is an Action for one of the actuators this service registered. Anything else is ignored.
    /// </summary>
    /// <returns>True when the unit accepted the command.</returns>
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

        string payload;
        WebsocketEvent optimistic;
        if (row.Capability == PowerCapability)
        {
            var state = evnt.NumericValue is float value && value != 0 ? "on" : "off";
            payload = state;
            optimistic = ValueFor(row.Id, "Power", state == "on" ? 1 : 0, state, "");
        }
        else
        {
            if (evnt.NumericValue is not float target)
            {
                logger.LogWarning("Action {EventId} for the target temperature carried no value", evnt.Id);
                return false;
            }
            payload = target.ToString(CultureInfo.InvariantCulture);
            optimistic = ValueFor(row.Id, "Target", target, "", "");
        }

        if (!await appliances.SendCommandAsync(row.DeviceId, row.Capability, payload, ct))
        {
            logger.LogWarning("Air conditioner {DeviceId} did not take {Capability} = {Payload}", row.DeviceId, row.Capability, payload);
            return false;
        }

        // Shown right away; the unit's own report follows once it has read the state back.
        await websocket.SendMessageAsync(optimistic, ct);
        return true;
    }

    private async Task Report(SmartThing row, AirConditionerState state, CancellationToken ct)
    {
        var evnt = ValueEvent(row, state);
        if (evnt != null)
        {
            await websocket.SendMessageAsync(evnt, ct);
        }
    }

    private static WebsocketEvent? ValueEvent(SmartThing row, AirConditionerState state)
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
