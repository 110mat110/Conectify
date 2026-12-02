using Newtonsoft.Json;

namespace Conectify.Services.Shelly.Models;
#pragma warning disable IDE1006 // Naming Styles File generatet

public class ShellyWS
{
    public string? Src { get; set; }
    public string? Dst { get; set; }
    public string? Method { get; set; }
    public Params? Params { get; set; }
    public Result? Result { get; set; }

    /// <summary>Set instead of <see cref="Result"/> when the device turned a request down.</summary>
    public RpcError? Error { get; set; }
}

public class RpcError
{
    public int Code { get; set; }
    public string? Message { get; set; }
}

/// <summary>
/// Shelly.GetStatus answers with the payload a notification puts under "params", only under
/// "result" - so reading a reply as a status needs this shape rather than <see cref="ShellyWS"/>.
/// </summary>
public class ShellyStatusReply
{
    public string? Src { get; set; }
    public Params? Result { get; set; }
}

public class Result
{
    public string? Name { get; set; }
    public string? Id { get; set; }
    public string? Mac { get; set; }
    public int Slot { get; set; }
    public string? Model { get; set; }
    public int Gen { get; set; }
    public string? FwId { get; set; }
    public string? Ver { get; set; }
    public string? App { get; set; }
    public bool AuthEn { get; set; }

    /// <summary>
    /// Shelly.GetDeviceInfo of a device with more profiles (2PM): "switch" or "cover". Missing on single-profile devices.
    /// </summary>
    public string? Profile { get; set; }
    public string? AuthDomain { get; set; }

    // Carried by a Wifi.GetStatus reply - the device's own LAN address, which is the only
    // trustworthy source when the service sits behind Docker NAT.
    [JsonProperty("sta_ip")]
    public string? StaIp { get; set; }
    public string? Ssid { get; set; }
    public int? Rssi { get; set; }
}

public class Params
{
    public double Ts { get; set; }
    public Ble? Ble { get; set; }
    public Cloud? Cloud { get; set; }
    [JsonProperty("input:0")]
    public Input? Input0 { get; set; }
    [JsonProperty("input:1")]
    public Input? Input1 { get; set; }
    [JsonProperty("input:2")]
    public Input? Input2 { get; set; }
    [JsonProperty("input:3")]
    public Input? Input3 { get; set; }
    public Mqtt? Mqtt { get; set; }

    [JsonProperty("switch:0")]
    public Switch? Switch0 { get; set; }
    [JsonProperty("switch:1")]
    public Switch? Switch1 { get; set; }
    [JsonProperty("switch:2")]
    public Switch? Switch2 { get; set; }
    [JsonProperty("switch:3")]
    public Switch? Switch3 { get; set; }

    /// <summary>
    /// A 2PM in cover (roller) mode has no switch:0 / switch:1 - both relays become this one component.
    /// </summary>
    [JsonProperty("cover:0")]
    public Cover? Cover0 { get; set; }
    public Sys? Sys { get; set; }
    public Wifi? Wifi { get; set; }
    public Ws? Ws { get; set; }

    [JsonProperty("pm1:0")]
    public Pm10? Pm0 { get; set; }

    [JsonProperty("em:0")]
    public Em0? em0 { get; set; }
    public Event[]? events { get; set; }

    /// <summary>The switch components the message carries, with their channel number.</summary>
    public IEnumerable<(int Channel, Switch State)> Switches()
    {
        if (Switch0 is not null) yield return (0, Switch0);
        if (Switch1 is not null) yield return (1, Switch1);
        if (Switch2 is not null) yield return (2, Switch2);
        if (Switch3 is not null) yield return (3, Switch3);
    }
}

public class Pm10
{
    public int Id { get; set; }
    public Energy? aenergy { get; set; }

    public float? apower { get; set; }
}

/// <summary>
/// Every measurement may be null, and a NotifyStatus carries only what changed - a missing value is unknown, not 0.
/// </summary>
public class Em0
{
    public float? a_act_power { get; set; }
    public float? a_aprt_power { get; set; }
    public float? a_current { get; set; }
    public float? a_freq { get; set; }
    public float? a_pf { get; set; }
    public float? a_voltage { get; set; }

    public float? b_act_power { get; set; }
    public float? b_aprt_power { get; set; }
    public float? b_current { get; set; }
    public float? b_freq { get; set; }
    public float? b_pf { get; set; }
    public float? b_voltage { get; set; }

    public float? c_act_power { get; set; }
    public float? c_aprt_power { get; set; }
    public float? c_current { get; set; }
    public float? c_freq { get; set; }
    public float? c_pf { get; set; }
    public float? c_voltage { get; set; }

    public float? n_current { get; set; }

    public float? total_act_power { get; set; }
    public float? total_aprt_power { get; set; }
    public float? total_current { get; set; }
}


public class Event
{
    /// <summary>E.g. "input:0", "sys", "wifi".</summary>
    public string? component { get; set; }

    /// <summary>Missing on events of components without instances (sys).</summary>
    public int? id { get; set; }

    public string? @event { get; set; }
}
public class Ble
{
}

public class Cloud
{
    public bool Connected { get; set; }
}

public class Input
{
    public int Id { get; set; }
    public bool? State { get; set; }
}

public class Mqtt
{
    public bool Connected { get; set; }
}

/// <summary>
/// A NotifyStatus carries only what changed, so a message about a switch may hold just its temperature or energy -
/// then <see cref="Output"/> is null and the relay state is simply not part of the message. (There is no "on" in the
/// status, that is only a parameter of Switch.Set.)
/// </summary>
public class Switch
{
    public int id { get; set; }
    public string? Source { get; set; }
    public bool? Output { get; set; }
    public Temperature? Temperature { get; set; }

    /// <summary>Instantaneous active power (W), on devices that meter it.</summary>
    public float? apower { get; set; }

    public Energy? aenergy { get; set; }
}

public class Cover
{
    public int id { get; set; }
    public string? Source { get; set; }

    /// <summary>open, closed, opening, closing, stopped, calibrating. Missing in deltas that only carry power.</summary>
    public string? State { get; set; }

    /// <summary>0-100, only once the cover has been calibrated.</summary>
    [JsonProperty("current_pos")]
    public int? CurrentPos { get; set; }

    /// <summary>
    /// Slats, 0 (closed) - 100 (open). Only while slat control is enabled on the device, null while the position is
    /// unknown. A "number" in the docs - a float, so a fraction does not throw the whole message away.
    /// </summary>
    [JsonProperty("slat_pos")]
    public float? SlatPos { get; set; }

    public float? apower { get; set; }
    public Temperature? Temperature { get; set; }
}

public class Energy
{
    [JsonProperty("by_minute")]
    public float[]? ByMinute { get; set; }

    [JsonProperty("minute_ts")]
    public long MinuteTs { get; set; }
    public double total { get; set; }
}

/// <summary>Both may be null (sensor not read yet) - a non-nullable field would throw away the whole message.</summary>
public class Temperature
{
    public double? TC { get; set; }
    public double? TF { get; set; }
}

public class Sys
{
    public string? Mac { get; set; }
    public bool RestartRequired { get; set; }
    public object? Time { get; set; }
    public object? Unixtime { get; set; }
    public int Uptime { get; set; }
    public int RamSize { get; set; }
    public int RamFree { get; set; }
    public int FsSize { get; set; }
    public int FsFree { get; set; }
    public int CfgRev { get; set; }
    public int KvsRev { get; set; }
    public int ScheduleRev { get; set; }
    public int WebhookRev { get; set; }
    public AvailableUpdates? AvailableUpdates { get; set; }
    public int ResetReason { get; set; }
}

public class AvailableUpdates
{
}

public class Wifi
{
    // Newtonsoft matches names case-insensitively but does not strip underscores, so the
    // snake_case key has to be spelled out or it silently stays null.
    [JsonProperty("sta_ip")]
    public string? StaIp { get; set; }
    public string? Status { get; set; }
    public string? Ssid { get; set; }
    public int? Rssi { get; set; }
}

public class Ws
{
    public bool Connected { get; set; }
}
