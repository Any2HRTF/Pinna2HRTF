using System.Globalization;
using System.Text.Json.Serialization;

namespace Pinna2HRTF.Windows;

internal sealed record GeometryValues(
    [property: JsonPropertyName("ear_distance_left")] double? Left,
    [property: JsonPropertyName("ear_distance_right")] double? Right)
{
    public double Distance => new[] { Left, Right }.Where(x => x.HasValue).Average(x => x!.Value);
    public GeometryValues AtDistance(double value)
    {
        var delta = value - Distance;
        var result = this with { Left = Left + delta, Right = Right + delta };
        result.Validate();
        return result;
    }
    public void Validate()
    {
        if (!double.IsFinite(Distance) || Distance <= 0 || new[] { Left, Right }.Any(x => x.HasValue && (!double.IsFinite(x.Value) || x < 0)))
            throw new InvalidDataException("Ear distance must be positive and leave both ear distances nonnegative, in millimetres.");
    }
}

internal static class HeadGeometry
{
    const double WarningEarDistanceMM = 50;
    public static bool NeedsWarning(double distance) => distance <= WarningEarDistanceMM;
    public static string Number(double value) => value.ToString("G17", CultureInfo.InvariantCulture);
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
