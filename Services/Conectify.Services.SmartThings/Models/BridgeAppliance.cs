namespace Conectify.Services.SmartThings.Models;

/// <summary>
/// One configured air conditioner as the bridge reports it from <c>GET /appliances</c>.
/// This is the bridge's own view - who the unit is and whether the bridge is talking to it -
/// as opposed to <see cref="BridgeDeviceState"/>, which carries the live sensor/actuator values.
/// </summary>
public class BridgeAppliance
{
    /// <summary>Stable id the bridge assigned this appliance; used to remove it.</summary>
    public string Id { get; set; } = string.Empty;

    /// <summary>The address on the LAN the user entered.</summary>
    public string Ip { get; set; } = string.Empty;

    /// <summary>Display name (the user's, or the unit's own once discovered).</summary>
    public string Name { get; set; } = string.Empty;

    /// <summary>OCF device id once the handshake has read it; null until then.</summary>
    public string? Di { get; set; }

    /// <summary>The secure DTLS port the bridge settled on, once connected.</summary>
    public int? Port { get; set; }

    /// <summary>True while the bridge has a live session to the unit.</summary>
    public bool Online { get; set; }

    /// <summary>Short connection status: starting / discovering / connecting / online / disconnected / error: ….</summary>
    public string Status { get; set; } = string.Empty;
}
