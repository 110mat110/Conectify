namespace Conectify.Services.SmartThings;

public class SmartThingsConfiguration(IConfiguration configuration) : Library.ConfigurationBase(configuration)
{
    /// <summary>
    /// The client certificate chain the air conditioners authorise (PEM). Minted once with the
    /// upstream smartthings-local <c>setup_cert.py</c>; see the service README.
    /// </summary>
    public string CertificatePath { get; set; } = "/config/client_fullchain.pem";

    /// <summary>The private key of <see cref="CertificatePath"/> (PEM, RSA or EC).</summary>
    public string KeyPath { get; set; } = "/config/client.key";

    /// <summary>
    /// Where the list of air conditioners added in the UI is kept. Put it on a writable volume so
    /// the list survives a restart.
    /// </summary>
    public string AppliancesFile { get; set; } = "/data/appliances.json";

    /// <summary>How often every resource is re-read; OBSERVE notifications update it in between.</summary>
    public int PollIntervalSeconds { get; set; } = 30;
}
