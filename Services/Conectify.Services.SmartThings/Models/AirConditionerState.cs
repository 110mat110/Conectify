namespace Conectify.Services.SmartThings.Models;

/// <summary>
/// One air conditioner's state, flattened from its OCF resources by <see cref="Local.AirConditioner"/>.
/// A field is null when the unit does not carry that resource (or has not reported it yet).
/// </summary>
public sealed record AirConditionerState
{
    /// <summary>OCF device id (a uuid), stable across restarts - used as the Conectify device id.</summary>
    public string Di { get; init; } = string.Empty;

    public string Name { get; init; } = string.Empty;

    /// <summary>True while the service has a live session to the unit; the values are the last known otherwise.</summary>
    public bool Online { get; init; }

    /// <summary>"on" / "off".</summary>
    public string? Power { get; init; }

    /// <summary>off / cool / heat / auto / dry / fan_only.</summary>
    public string? HvacMode { get; init; }

    public float? CurrentTemperature { get; init; }

    public float? TargetTemperature { get; init; }

    public float? MinTemperature { get; init; }

    public float? MaxTemperature { get; init; }

    public float TemperatureStep { get; init; } = 1;

    /// <summary>"C" / "F".</summary>
    public string? TemperatureUnit { get; init; }

    public float? Humidity { get; init; }

    /// <summary>The unit's own fan-speed label, lower case (auto, low, mid, high, turbo, ...).</summary>
    public string? FanMode { get; init; }

    /// <summary>off / both / vertical / horizontal.</summary>
    public string? SwingMode { get; init; }
}
