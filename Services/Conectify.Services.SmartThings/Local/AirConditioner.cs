using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Conectify.Services.SmartThings.Models;

namespace Conectify.Services.SmartThings.Local;

/// <summary>
/// Samsung air-conditioner OCF resources: which ones to read, how they flatten into an
/// <see cref="AirConditionerState"/>, and the body to POST for a command.
///
/// The resource layout, field names and write shapes come from the localthings Home Assistant
/// integration (MIT, see NOTICE), checked against an AR60F09C1AWNEU (WindFree Comfort, TP1X_RAC).
/// Live representations from that unit:
/// <code>
/// /power/vs/0          {"x.com.samsung.da.power":"Off", ...}
/// /mode/vs/0           {"x.com.samsung.da.modes":["Auto"], "x.com.samsung.da.supportedModes":[...], ...}
/// /temperatures/vs/0   {"x.com.samsung.da.items":[{"x.com.samsung.da.id":"0", "x.com.samsung.da.current":"23.0",
///                       "x.com.samsung.da.desired":"24.0", "x.com.samsung.da.minimum":"16", "x.com.samsung.da.maximum":"30",
///                       "x.com.samsung.da.increment":"1", "x.com.samsung.da.unit":"Celsius"}]}
/// /humidity/vs/0       {"x.com.samsung.da.humidity":"0", "x.com.samsung.da.fivepercentHumidity":"29"}
/// /wind/strength/vs/0  {"x.com.samsung.da.modes":"0"}
/// /wind/direction/vs/0 {"x.com.samsung.da.modes":"Fix"}
/// </code>
/// Boards differ in which of these they carry, so every read falls back.
/// </summary>
public static class AirConditioner
{
    public const string PowerHref = "/power/vs/0";
    public const string PowerOcfHref = "/power/0";
    public const string ModeHref = "/mode/vs/0";
    public const string CurrentTemperatureOcfHref = "/temperature/current/0";
    public const string DesiredTemperatureOcfHref = "/temperature/desired/0";
    public const string TemperaturesHref = "/temperatures/vs/0";
    public const string TemperatureControlHref = "/temperature/control/vs/0";
    public const string HumidityHref = "/humidity/vs/0";
    public const string WindStrengthHref = "/wind/strength/vs/0";
    public const string WindDirectionHref = "/wind/direction/vs/0";

    /// <summary>
    /// What is observed and polled. Only the vendor /x/vs/0 resources push notifications. The OCF
    /// twins (/power/0, /temperature/{current,desired}/0) are not read: on the TP1X_RAC family they
    /// time out, and the vendor resources carry the same state on every family seen.
    /// <see cref="Flatten"/> still prefers an OCF reading when one is present.
    /// </summary>
    public static readonly IReadOnlyList<string> Resources =
        [PowerHref, ModeHref, TemperaturesHref, HumidityHref, WindStrengthHref, WindDirectionHref];

    // Normalised to the vocabulary Conectify / Home Assistant use: off, cool, heat, auto, dry, fan_only.
    private static readonly Dictionary<string, string> DeviceToHvac = new()
    {
        ["CoolClean"] = "cool",
        ["DryClean"] = "dry",
        ["Cool"] = "cool",
        ["Dry"] = "dry",
        ["IndoorDehumidification"] = "dry",
        ["Heat"] = "heat",
        ["Auto"] = "auto",
        ["AIComfort"] = "auto",
        ["Fan"] = "fan_only",
        ["Wind"] = "fan_only",
        ["Purification"] = "fan_only",
        ["Ventilation"] = "fan_only",
        ["SmartVentilation"] = "fan_only",
    };

    private static readonly Dictionary<string, string> DeviceToSwing = new()
    {
        ["Fix"] = "off",
        ["All"] = "both",
        ["Up_And_Low"] = "vertical",
        ["Left_And_Right"] = "horizontal",
    };

    private static readonly HashSet<string> PowerOnWords = ["on", "1", "true", "heat", "cool", "auto", "dry", "fan_only"];

    /// <summary>A climate unit: a mode resource and a vendor or OCF temperature resource.</summary>
    public static bool IsAirConditioner(IReadOnlyDictionary<string, JsonNode?> resources) =>
        resources.ContainsKey(ModeHref) && (resources.ContainsKey(TemperaturesHref) || resources.ContainsKey(CurrentTemperatureOcfHref));

    public static AirConditionerState Flatten(IReadOnlyDictionary<string, JsonNode?> resources, string di, string name, bool online)
    {
        var power = PowerOn(resources);
        var mode = Text(First(Field(resources, ModeHref, "x.com.samsung.da.modes")));

        var item = TemperatureItem(resources);
        float? current, target, min, max;
        string unit;
        if (OcfTemperatureAuthoritative(resources))
        {
            var currentRep = Resource(resources, CurrentTemperatureOcfHref);
            var desiredRep = Resource(resources, DesiredTemperatureOcfHref);
            current = Num(currentRep?["temperature"]);
            target = Num(desiredRep?["temperature"]);
            var range = (desiredRep?["range"] ?? currentRep?["range"]) as JsonArray;
            (min, max) = range is { Count: 2 } ? (Num(range[0]), Num(range[1])) : (null, null);
            unit = NormalizeUnit(Text(desiredRep?["units"] ?? currentRep?["units"]));
        }
        else
        {
            current = Num(item?["x.com.samsung.da.current"]);
            target = Num(item?["x.com.samsung.da.desired"]);
            min = Num(item?["x.com.samsung.da.minimum"]);
            max = Num(item?["x.com.samsung.da.maximum"]);
            unit = NormalizeUnit(Text(item?["x.com.samsung.da.unit"]));
        }

        var step = Num(item?["x.com.samsung.da.increment"] ?? Field(resources, TemperatureControlHref, "x.com.samsung.da.increment"));

        var fanCode = Text(First(Field(resources, WindStrengthHref, "x.com.samsung.da.modes")));
        var swingCode = Text(First(Field(resources, WindDirectionHref, "x.com.samsung.da.modes")));

        return new AirConditionerState
        {
            Di = di,
            Name = name,
            Online = online,
            Power = power switch { true => "on", false => "off", null => null },
            HvacMode = power == false ? "off" : mode is null ? null : DeviceToHvac.GetValueOrDefault(mode, "auto"),
            CurrentTemperature = current,
            TargetTemperature = target,
            MinTemperature = min,
            MaxTemperature = max,
            TemperatureStep = step is > 0 ? step.Value : 1,
            TemperatureUnit = unit,
            Humidity = Humidity(Resource(resources, HumidityHref)),
            FanMode = fanCode is null ? null : FanLabels(Resource(resources, WindStrengthHref)).GetValueOrDefault(fanCode),
            SwingMode = swingCode is null ? null : DeviceToSwing.GetValueOrDefault(swingCode, "off"),
        };
    }

    /// <summary>
    /// The resource and body to POST for a command, or null when the payload makes no sense for it.
    /// <list type="bullet">
    /// <item><c>power</c>: on / off (also 1 / 0, true, or an hvac mode, which all mean on).</item>
    /// <item><c>target_temperature</c>: a number, rounded to the unit's step and kept in its range.</item>
    /// </list>
    /// </summary>
    public static (string Href, JsonObject Body)? Command(string capability, string payload, IReadOnlyDictionary<string, JsonNode?> resources) => capability switch
    {
        "power" => (PowerHref, new JsonObject { ["x.com.samsung.da.power"] = PowerOnWords.Contains(payload.Trim().ToLowerInvariant()) ? "On" : "Off" }),
        "target_temperature" => TargetTemperature(payload, resources),
        _ => null,
    };

    private static (string Href, JsonObject Body)? TargetTemperature(string payload, IReadOnlyDictionary<string, JsonNode?> resources)
    {
        if (Num(JsonValue.Create(payload)) is not float value)
        {
            return null;
        }

        var state = Flatten(resources, string.Empty, string.Empty, true);
        var step = (double)state.TemperatureStep;
        var quantized = Math.Round(Math.Round(value / step) * step, 2);
        if (state.MinTemperature is float min && quantized < min) quantized = min;
        if (state.MaxTemperature is float max && quantized > max) quantized = max;

        if (OcfTemperatureAuthoritative(resources))
        {
            return (DesiredTemperatureOcfHref, new JsonObject { ["temperature"] = quantized });
        }

        // The vendor resource carries the setpoint as text, whole numbers without ".0" - as the unit itself writes them.
        var text = quantized == Math.Floor(quantized)
            ? ((long)quantized).ToString(CultureInfo.InvariantCulture)
            : quantized.ToString(CultureInfo.InvariantCulture);
        return (TemperaturesHref, new JsonObject
        {
            ["x.com.samsung.da.items"] = new JsonArray(new JsonObject
            {
                ["x.com.samsung.da.id"] = "0",
                ["x.com.samsung.da.desired"] = text,
            }),
        });
    }

    private static bool? PowerOn(IReadOnlyDictionary<string, JsonNode?> resources)
    {
        if (Text(Field(resources, PowerHref, "x.com.samsung.da.power")) is string power)
        {
            return string.Equals(power, "on", StringComparison.OrdinalIgnoreCase);
        }
        if (Resource(resources, PowerOcfHref) is JsonObject ocf && ocf.TryGetPropertyValue("value", out var value) && value is JsonValue v)
        {
            return v.GetValueKind() switch
            {
                JsonValueKind.True => true,
                JsonValueKind.False => false,
                _ => Num(v) is float n ? n != 0 : !string.IsNullOrEmpty(Text(v)),
            };
        }
        return null;
    }

    /// <summary>
    /// localthings' reading: a unit with the five-percent field reports through it (0 included);
    /// otherwise the plain field counts only when non-zero, as units without a sensor report a constant 0.
    /// </summary>
    private static float? Humidity(JsonObject? rep)
    {
        if (rep is null)
        {
            return null;
        }
        if (rep.TryGetPropertyValue("x.com.samsung.da.fivepercentHumidity", out var fivePercent))
        {
            return Num(fivePercent);
        }
        if (rep.TryGetPropertyValue("x.com.samsung.da.humidity", out var humidity))
        {
            return Num(humidity) is float value && value != 0 ? value : null;
        }
        return null;
    }

    /// <summary>Fan code → label, lower case, from the unit's parallel supportedModes / modesName arrays.</summary>
    private static Dictionary<string, string> FanLabels(JsonObject? rep)
    {
        var labels = new Dictionary<string, string>();
        if (rep?["x.com.samsung.da.supportedModes"] is JsonArray codes && rep["x.com.samsung.da.modesName"] is JsonArray names)
        {
            for (var i = 0; i < Math.Min(codes.Count, names.Count); i++)
            {
                if (Text(codes[i]) is string code && Text(names[i]) is string name)
                {
                    labels[code] = name.ToLowerInvariant();
                }
            }
        }
        return labels;
    }

    private static bool OcfTemperatureAuthoritative(IReadOnlyDictionary<string, JsonNode?> resources) =>
        Resource(resources, CurrentTemperatureOcfHref) is { Count: > 0 };

    private static JsonObject? TemperatureItem(IReadOnlyDictionary<string, JsonNode?> resources) =>
        Field(resources, TemperaturesHref, "x.com.samsung.da.items") is JsonArray { Count: > 0 } items ? items[0] as JsonObject : null;

    private static string NormalizeUnit(string? raw) =>
        raw?.Trim().ToLowerInvariant() is "f" or "fahrenheit" or "°f" ? "F" : "C";

    private static JsonObject? Resource(IReadOnlyDictionary<string, JsonNode?> resources, string href) =>
        resources.TryGetValue(href, out var rep) ? rep as JsonObject : null;

    private static JsonNode? Field(IReadOnlyDictionary<string, JsonNode?> resources, string href, string field) =>
        Resource(resources, href)?[field];

    private static JsonNode? First(JsonNode? node) => node is JsonArray array ? (array.Count > 0 ? array[0] : null) : node;

    private static string? Text(JsonNode? node) => node is JsonValue value
        ? value.GetValueKind() switch
        {
            JsonValueKind.String => value.GetValue<string>(),
            JsonValueKind.Number => value.ToJsonString(),
            JsonValueKind.True => "true",
            JsonValueKind.False => "false",
            _ => null,
        }
        : null;

    private static float? Num(JsonNode? node)
    {
        if (node is not JsonValue value)
        {
            return null;
        }

        var text = value.GetValueKind() switch
        {
            JsonValueKind.String => value.GetValue<string>(),
            JsonValueKind.Number => value.ToJsonString(),
            _ => null,
        };
        return double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var number) && double.IsFinite(number)
            ? (float)number
            : null;
    }
}
