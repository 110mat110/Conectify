namespace Conectify.Server;

public class Configuration
{
    public Configuration(IConfiguration configuration)
    {
        configuration.Bind(this);
    }

    public string HistoryService { get; set; } = string.Empty;

    /// <summary>Base URL of the UI service, told to refresh its metadata cache whenever metadata change. Empty = not told.</summary>
    public string UiService { get; set; } = string.Empty;

    public Guid DeviceId { get; set; } = Guid.NewGuid();

    public string GitToken { get; set; } = string.Empty;
}
