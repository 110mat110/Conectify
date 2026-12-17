namespace Conectify.Services.SmartThings.Models;

/// <summary>
/// One air conditioner as the local bridge reports it (GET /devices, GET /devices/{di}).
/// JSON keys are snake_case; the service deserializes with <see cref="System.Text.Json.JsonNamingPolicy.SnakeCaseLower"/>.
/// A field is null when the board does not carry that resource.
/// </summary>
public class BridgeDeviceState
{
    /// <summary>OCF device id (a uuid), stable across restarts - used as the Conectify device id.</summary>
    public string Di { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public bool Online { get; set; }

    public string? Power { get; set; }          // "on" / "off"
    public string? HvacMode { get; set; }        // off/cool/heat/auto/dry/fan_only

    public float? CurrentTemperature { get; set; }
    public float? TargetTemperature { get; set; }
    public float? MinTemperature { get; set; }
    public float? MaxTemperature { get; set; }
    public float? TemperatureStep { get; set; }
    public string? TemperatureUnit { get; set; } // "C" / "F"

    public float? Humidity { get; set; }
}
