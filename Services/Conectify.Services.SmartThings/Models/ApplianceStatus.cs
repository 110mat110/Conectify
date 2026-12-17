namespace Conectify.Services.SmartThings.Models;

/// <summary>
/// One configured air conditioner and the state of the service's connection to it, for the UI -
/// as opposed to <see cref="AirConditionerState"/>, which carries the unit's values.
/// </summary>
public sealed record ApplianceStatus
{
    /// <summary>Stable id the service assigned when the unit was added; used to remove it.</summary>
    public string Id { get; init; } = string.Empty;

    /// <summary>The LAN address the user entered.</summary>
    public string Ip { get; init; } = string.Empty;

    /// <summary>Display name: the user's, or the unit's own once read.</summary>
    public string Name { get; init; } = string.Empty;

    /// <summary>OCF device id once the unit has reported it; null until then.</summary>
    public string? Di { get; init; }

    /// <summary>The secure DTLS port found for the unit.</summary>
    public int? Port { get; init; }

    public bool Online { get; init; }

    /// <summary>starting / discovering / connecting / online / disconnected / stopped / error: ….</summary>
    public string Status { get; init; } = string.Empty;
}
