namespace Conectify.Services.Dashboard.Models;

public record DashboardApi
{
    public Guid Id { get; set; }
    public string Background { get; set; } = string.Empty;

    public string Name { get; set; } = string.Empty;

    public int Type { get; set; }

    /// <summary>Version of the uploaded map image (unix ms of the upload), null when the dashboard has no map.</summary>
    public long? MapVersion { get; set; }

    public IEnumerable<DashboardDeviceApi> DashboardDevices { get; set; } = [];
}

public record DashboardDeviceApi
{
    public Guid Id { get; set; }

    public Guid DeviceId { get; set; }

    public int PosX { get; set; }

    public int PosY { get; set; }

    public string SourceType { get; set; } = null!;
}
