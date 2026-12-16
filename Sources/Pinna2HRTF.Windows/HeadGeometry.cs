using System.Globalization;
using System.Text.Json.Serialization;

namespace Pinna2HRTF.Windows;

internal sealed record GeometryValues(
    [property: JsonPropertyName("ear_distance_left")] double? Left,
    [property: JsonPropertyName("ear_distance_right")] double? Right,
    [property: JsonPropertyName("ear_distance")] double Distance,
    [property: JsonPropertyName("ear_lateral_offset_mm")] double Offset,
    [property: JsonPropertyName("head_radius_mm")] double HeadRadius,
    [property: JsonPropertyName("neck_diameter_mm")] double NeckDiameter,
    [property: JsonPropertyName("neck_height_above_torso_mm")] double NeckHeight,
    [property: JsonPropertyName("head_diameter_mm")] double HeadDiameter,
    [property: JsonPropertyName("head_depth_mm")] double HeadDepth,
    [property: JsonPropertyName("head_height_mm")] double HeadHeight,
    [property: JsonPropertyName("measurement")] System.Text.Json.JsonElement Measurement,
    [property: JsonPropertyName("shape_key")] string? ShapeKey,
    [property: JsonPropertyName("preview_key")] string? PreviewKey,
    [property: JsonPropertyName("ear_keys")] Dictionary<string, string>? EarKeys);

internal static class HeadGeometry
{
    const double WarningEarDistanceMM = 50;
    public static bool NeedsWarning(double distance) => distance <= WarningEarDistanceMM;
    public static string Number(double value) => value.ToString("G17", CultureInfo.InvariantCulture);
    public static List<string> Arguments(PreprocessingSettings settings, string? earDistance)
    {
        var arguments = new List<string>();
        if (!string.IsNullOrWhiteSpace(earDistance)) arguments.Add("--ear-distance=" + Number(Parse(earDistance)));
        if (!string.IsNullOrWhiteSpace(settings.EarLateralOffsetMM)) arguments.Add("--ear-lateral-offset=" + Number(Parse(settings.EarLateralOffsetMM)));
        if (!string.IsNullOrWhiteSpace(settings.HeadRadiusMM)) arguments.Add("--head-radius=" + Number(Parse(settings.HeadRadiusMM)));
        else arguments.Add("--head-radius-factor=" + Number(Parse(settings.HeadRadiusFactor)));
        arguments.Add("--head-width-factor=" + Number(Parse(settings.HeadWidthFactor)));
        arguments.Add("--head-height-factor=" + Number(Parse(settings.HeadHeightFactor)));
        arguments.Add("--head-taper-percent=" + Number(Parse(settings.HeadTaperPercent)));
        arguments.Add("--torso-mode=" + settings.TorsoMode);
        arguments.Add("--torso-width-mm=" + Number(Parse(settings.TorsoWidthMM)));
        arguments.Add("--torso-depth-mm=" + Number(Parse(settings.TorsoDepthMM)));
        arguments.Add("--torso-height-mm=" + Number(Parse(settings.TorsoHeightMM)));
        return arguments;
    }
    public static double Parse(string value)
    {
        if (!double.TryParse(value.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var result) || !double.IsFinite(result))
            throw new InvalidDataException("Enter a finite number in millimetres.");
        return result;
    }
    public static void AtomicWrite(string path, string contents)
    {
        var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try { File.WriteAllText(temporary, contents); File.Move(temporary, path, true); }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }
}
