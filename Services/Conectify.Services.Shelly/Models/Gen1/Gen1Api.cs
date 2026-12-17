using Newtonsoft.Json;

namespace Conectify.Services.Shelly.Models.Gen1;

#pragma warning disable IDE1006 // Naming Styles - the shapes of the Gen1 HTTP API

/// <summary>
/// GET /shelly - the one resource a Gen1 device serves without a login. Gen2+ devices answer it too, with "gen" and
/// "model" in place of "type".
/// </summary>
public class Gen1DeviceInfo
{
    /// <summary>Model code, e.g. "SHPLG-S".</summary>
    public string? Type { get; set; }
    public string? Mac { get; set; }

    /// <summary>Restricted login is on - every other resource then asks for Basic auth.</summary>
    public bool Auth { get; set; }
    public string? Fw { get; set; }

    /// <summary>Set only by Gen2 and newer devices.</summary>
    public int? Gen { get; set; }
}

/// <summary>GET /settings - only what is needed to name the device.</summary>
public class Gen1Settings
{
    public Gen1SettingsDevice? Device { get; set; }

    /// <summary>Set by the user in the device's web UI, null until then.</summary>
    public string? Name { get; set; }
}

public class Gen1SettingsDevice
{
    public string? Type { get; set; }
    public string? Mac { get; set; }

    /// <summary>E.g. "shellyplug-s-C45BBE" - fixed, derived from the MAC.</summary>
    public string? Hostname { get; set; }
}

/// <summary>
/// GET /status. Unlike a Gen2 NotifyStatus it is always the whole state - a missing value means the device does not
/// have it (a Plug has no temperature, a Plug S has).
/// </summary>
public class Gen1Status
{
    [JsonProperty("wifi_sta")]
    public Gen1WifiStatus? WifiSta { get; set; }
    public Gen1Cloud? Cloud { get; set; }
    public string? Mac { get; set; }

    /// <summary>Seconds since boot.</summary>
    public int? Uptime { get; set; }
    public List<Gen1Relay>? Relays { get; set; }
    public List<Gen1Meter>? Meters { get; set; }

    /// <summary>Plug S only.</summary>
    public Gen1Temperature? Tmp { get; set; }
    public Gen1Update? Update { get; set; }

    /// <summary>
    /// The same status in the shape a Gen2 device reports it, so it goes through the same handling: relay N becomes
    /// switch:N, with the power of meter N - on the plugs each relay has the meter of the same number.
    /// </summary>
    public Params ToParams()
    {
        var parameters = new Params();

        if (WifiSta is not null)
        {
            parameters.Wifi = new Wifi { StaIp = WifiSta.Ip, Ssid = WifiSta.Ssid, Rssi = WifiSta.Rssi };
        }

        if (Cloud is not null)
        {
            parameters.Cloud = new Models.Cloud { Connected = Cloud.Connected };
        }

        if (Mac is not null || Uptime is not null)
        {
            parameters.Sys = new Sys { Mac = Mac, Uptime = Uptime ?? 0 };
        }

        var temperature = Tmp?.IsValid == true ? new Temperature { TC = Tmp.TC } : null;
        for (var channel = 0; channel < (Relays?.Count ?? 0); channel++)
        {
            var meter = Meters is not null && channel < Meters.Count ? Meters[channel] : null;
            SetSwitch(parameters, channel, Relays![channel].ToSwitch(channel, meter, temperature));
        }

        return parameters;
    }

    private static void SetSwitch(Params parameters, int channel, Switch state)
    {
        switch (channel)
        {
            case 0: parameters.Switch0 = state; break;
            case 1: parameters.Switch1 = state; break;
            case 2: parameters.Switch2 = state; break;
            case 3: parameters.Switch3 = state; break;
        }
    }
}

public class Gen1WifiStatus
{
    public bool Connected { get; set; }
    public string? Ssid { get; set; }
    public string? Ip { get; set; }
    public int? Rssi { get; set; }
}

public class Gen1Cloud
{
    public bool Enabled { get; set; }
    public bool Connected { get; set; }
}

/// <summary>An item of /status "relays", and the answer to GET /relay/N?turn=on|off.</summary>
public class Gen1Relay
{
    [JsonProperty("ison")]
    public bool? IsOn { get; set; }

    /// <summary>The relay was turned off because the load went over the configured maximum.</summary>
    public bool? Overpower { get; set; }

    /// <summary>What switched it last: http, button, schedule, ...</summary>
    public string? Source { get; set; }

    public Switch ToSwitch(int channel, Gen1Meter? meter, Temperature? temperature) => new()
    {
        id = channel,
        Source = Source,
        Output = IsOn,
        // A reading the device itself marks invalid is unknown, not 0 W.
        apower = meter?.IsValid == false ? null : meter?.Power,
        Temperature = temperature,
    };
}

public class Gen1Meter
{
    /// <summary>Instantaneous power (W).</summary>
    public float? Power { get; set; }

    [JsonProperty("is_valid")]
    public bool? IsValid { get; set; }

    /// <summary>Energy since boot, in watt-minutes.</summary>
    public double? Total { get; set; }
}

public class Gen1Temperature
{
    [JsonProperty("tC")]
    public double? TC { get; set; }

    [JsonProperty("is_valid")]
    public bool? IsValid { get; set; }
}

public class Gen1Update
{
    /// <summary>The firmware that runs now.</summary>
    [JsonProperty("old_version")]
    public string? OldVersion { get; set; }
}
