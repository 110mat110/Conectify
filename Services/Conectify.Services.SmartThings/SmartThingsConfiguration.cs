namespace Conectify.Services.SmartThings;

public class SmartThingsConfiguration(IConfiguration configuration) : Library.ConfigurationBase(configuration)
{
    /// <summary>
    /// Base URL of the local bridge sidecar (Conectify.Services.SmartThings.Bridge), which talks
    /// to the air conditioners over CoAP-DTLS. This service polls it and posts commands to it
    /// instead of calling the paid Samsung cloud API.
    /// </summary>
    public string BridgeAddress { get; set; } = "http://smartthings-bridge:8080";
}
