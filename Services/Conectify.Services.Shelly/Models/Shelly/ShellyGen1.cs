namespace Conectify.Services.Shelly.Models.Shelly;

/// <summary>
/// A Gen1 device. It has no outbound websocket, so it does not dial in - the service polls it over HTTP at
/// <see cref="Address"/> (see <see cref="Services.ShellyGen1Service"/>).
/// </summary>
public abstract class ShellyGen1 : Shelly
{
    /// <summary>IP address or host name the device answers on, as entered on the dashboard.</summary>
    public string Address { get; set; } = string.Empty;

    /// <summary>
    /// Model code from GET /shelly, e.g. "SHPLG-S". Stored with the device, so after a restart of the service it is
    /// known what to poll, and the device registered with the server, without the device having to answer first.
    /// It also tells a stored Gen1 device from the Gen2+ ones, which do not have it.
    /// </summary>
    public string Model { get; set; } = string.Empty;
}

/// <summary>Shelly Plug, Plug S, Plug US and Plug E - one relay with a power meter.</summary>
public class ShellyPlugGen1 : ShellyGen1
{
    public ShellyPlugGen1()
    {
    }

    public ShellyPlugGen1(string name, string id)
    {
        Name = name;
        Id = id;
        Switches =
        [
            new Switch()
            {
                ShellyId = 0,
                SensorId = Guid.NewGuid(),
                ActuatorId = Guid.NewGuid(),
                Power = new Power()
                {
                    ShellyId = 0,
                    SensorId = Guid.NewGuid(),
                },
            }
        ];
        DetachedInputs = [];
        Powers = [];
    }
}
