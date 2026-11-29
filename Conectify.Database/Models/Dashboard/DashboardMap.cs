using Conectify.Database.Interfaces;

namespace Conectify.Database.Models.Dashboard;

/// <summary>
/// Background image of a <see cref="DashboardType.Map"/> dashboard. Kept in its own table so listing
/// dashboards never drags the image bytes along.
/// </summary>
public class DashboardMap : IEntity
{
    public Guid Id { get; set; }

    public Guid DashboardId { get; set; }

    public string ContentType { get; set; } = string.Empty;

    public byte[] Data { get; set; } = [];

    /// <summary>Unix ms of the upload - doubles as the cache-busting version of the image URL.</summary>
    public long UploadedAt { get; set; }
}
