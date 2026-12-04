using Conectify.Services.UI.Models;
using Conectify.Shared.Library;
using Conectify.Shared.Library.Models;
using Conectify.Shared.Library.Models.Values;

namespace Conectify.Services.UI.Services;

/// <summary>
/// Turns raw metadata + history values into the pre-computed shapes the cubes render, so the
/// browser never has to interpret metadata itself.
/// </summary>
public static class UiCubeMapper
{
    private const string VisibleMeta = "Visible";
    private const string NameMeta = "Name";
    private const string ThresholdMeta = "Threshold";
    private const string IoTypeMeta = "IOType";
    private const string CoverDownMeta = Constants.Metadatas.CoverDown;
    private const string CoverTiltMeta = Constants.Metadatas.CoverTilt;
    private const string CoverPositionMeta = Constants.Metadatas.CoverPosition;

    public const int CoverIoType = 5;

    // Metadata we consume here - excluded from the icon list since it never maps to an icon.
    private static readonly HashSet<string> ControlMeta = new(StringComparer.Ordinal)
    {
        VisibleMeta, NameMeta, ThresholdMeta, IoTypeMeta, CoverDownMeta, CoverTiltMeta, CoverPositionMeta,
    };

    private static bool IsCoverDown(ApiMetadata m) =>
        m.MetadataId == Constants.Metadatas.CoverDownMetadata || m.Name == CoverDownMeta;

    /// <summary>
    /// A cover is two actuators shown as one: the actuator carrying IOType "Cover" drives the "up" direction and its
    /// CoverDown metadata holds the id of the actuator that drives "down". Null when the metadata is missing or bad.
    /// </summary>
    public static Guid? CoverDown(IReadOnlyCollection<ApiMetadata> metadata) =>
        Guid.TryParse(metadata.FirstOrDefault(IsCoverDown)?.StringValue, out var id) ? id : null;

    /// <summary>The actuator turning the cover's slats (CoverTilt metadata). Null when the metadata is missing or bad.</summary>
    public static Guid? CoverTilt(IReadOnlyCollection<ApiMetadata> metadata) =>
        Guid.TryParse(metadata.FirstOrDefault(m => m.Name == CoverTiltMeta)?.StringValue, out var id) ? id : null;

    /// <summary>The sensor with the cover's position (CoverPosition metadata). Null when the metadata is missing or bad.</summary>
    public static Guid? CoverPosition(IReadOnlyCollection<ApiMetadata> metadata) =>
        Guid.TryParse(metadata.FirstOrDefault(m => m.Name == CoverPositionMeta)?.StringValue, out var id) ? id : null;

    public static bool IsVisible(IReadOnlyCollection<ApiMetadata> metadata)
    {
        var visible = metadata.FirstOrDefault(m => m.Name == VisibleMeta);
        return visible is null || (visible.NumericValue ?? 0) > 0;
    }

    public static string? ShowName(IReadOnlyCollection<ApiMetadata> metadata) =>
        metadata.FirstOrDefault(m => m.Name == NameMeta)?.StringValue;

    public static List<UiThreshold> Thresholds(IReadOnlyCollection<ApiMetadata> metadata) =>
        metadata
            .Where(m => m.Name == ThresholdMeta)
            .Select(m => new UiThreshold { Min = m.MinVal ?? 0, Max = m.MaxVal ?? 0, Color = m.StringValue })
            .ToList();

    public static List<UiIcon> Icons(IReadOnlyCollection<ApiMetadata> metadata) =>
        metadata
            .Where(m => !ControlMeta.Contains(m.Name) && !IsCoverDown(m))
            .Select(m => new UiIcon { Name = m.Name, StringValue = m.StringValue })
            .ToList();

    public static (int IoType, float Min, float Max, float Value) IoType(IReadOnlyCollection<ApiMetadata> metadata)
    {
        var io = metadata.FirstOrDefault(m => m.Name == IoTypeMeta);
        if (io is null)
        {
            return (-1, 0, 0, 0);
        }

        var type = io.StringValue switch
        {
            "Linear" => 0,
            "Binary" => 1,
            "Trigger" => 2,
            "Color" => 3,
            "CCT" => 4,
            "Cover" => CoverIoType,
            _ => -1,
        };

        return (type, io.MinVal ?? 0, io.MaxVal ?? 0, io.NumericValue ?? 0);
    }

    public static UiValue? ToUiValue(ApiEvent? e) => e is null ? null : new UiValue
    {
        Name = e.Name,
        Unit = e.Unit,
        StringValue = e.StringValue,
        NumericValue = e.NumericValue,
        TimeCreated = e.TimeCreated,
    };

    public static List<double?[]> ToPoints(IEnumerable<ApiEvent> values) =>
        values.Select(e => new double?[] { e.TimeCreated, e.NumericValue }).ToList();
}
