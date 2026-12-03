using System.Globalization;
using System.Text.Json.Serialization;

namespace Pinna2HRTF.Windows;

internal sealed record GeometryValues(
    [property: JsonPropertyName("ear_distance_left")] double? Left,
    [property: JsonPropertyName("ear_distance_right")] double? Right,
    [property: JsonPropertyName("ear_distance")] double Distance);

internal static class HeadGeometry
{
    const double WarningEarDistanceMM = 50;
    public static bool NeedsWarning(double distance) => distance <= WarningEarDistanceMM;
    public static string Number(double value) => value.ToString("G17", CultureInfo.InvariantCulture);
    public static List<string> Arguments(PreprocessingSettings settings, string? earDistance)
    {
        var arguments = new List<string>();
        if (earDistance != null) arguments.Add("--ear-distance=" + Number(Parse(earDistance)));
        if (!string.IsNullOrWhiteSpace(settings.EarLateralOffsetMM)) arguments.Add("--ear-lateral-offset=" + Number(Parse(settings.EarLateralOffsetMM)));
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
