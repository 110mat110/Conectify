namespace Conectify.Services.Shelly.Models.Shelly;

public interface IShelly
{
    public string Name { get; set; }
    public string Id { get; set; }
    public List<Switch> Switches { get; set; }
    public List<DetachedInput> DetachedInputs { get; set; }
    public List<Power> Powers { get; set; }

    /// <summary>Slat control of a cover - only on devices that have a cover mode (2PM), null on the others.</summary>
    public CoverTilt? Tilt { get; set; }

    /// <summary>
    /// Sensor for where a cover stands, 0 % closed - 100 % open - only on devices that have a cover mode (2PM), null on
    /// the others. Read only: the device knows its position once calibrated.
    /// </summary>
    public Guid? CoverPositionSensorId { get; set; }
}

public class Shelly() : IShelly
{
    public string Name { get; set; } = string.Empty;
    public List<Switch> Switches { get; set; } = [];
    public List<DetachedInput> DetachedInputs { get; set; } = [];
    public List<Power> Powers { get; set; } = [];
    public CoverTilt? Tilt { get; set; }
    public Guid? CoverPositionSensorId { get; set; }

    public string Id { get; set; } = null!;
}

/// <summary>
/// The slats of a cover, 0 % closed - 100 % open: the actuator turns them (Cover.GoToPosition slat_pos), the sensor
/// carries the position the device reports. Does anything only in cover mode, with slat control enabled on the device.
/// </summary>
public class CoverTilt
{
    public Guid ActuatorId { get; set; }
    public Guid SensorId { get; set; }

    public static CoverTilt Create() => new() { ActuatorId = Guid.NewGuid(), SensorId = Guid.NewGuid() };
}

public class Switch
{
    public int ShellyId { get; set; }

    public Guid ActuatorId { get; set; }

    public Guid SensorId { get; set; }
    public Power? Power { get; set; }
}

public class DetachedInput
{
    public int ShellyId { get; set; }
    public Guid SensorId { get; set; }
}

public class Power
{
    public int ShellyId { get; set; }
    public Guid SensorId { get; set; }
}