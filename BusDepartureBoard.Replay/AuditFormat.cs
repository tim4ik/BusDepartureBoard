using System.Globalization;

namespace BusDepartureBoard.Replay;

/// <summary>Numbers and file names as every audit report prints them: invariant culture, and <c>-</c> when there is no value.</summary>
internal static class AuditFormat
{
    public static string Pct(int part, int whole) => whole == 0 ? "-" : Pct((double)part / whole);

    public static string Pct(double? ratio) =>
        ratio is { } r ? (r * 100).ToString("0.0", CultureInfo.InvariantCulture) + "%" : "-";

    public static string Num(double? value) =>
        value is { } v ? v.ToString("0.0", CultureInfo.InvariantCulture) : "-";

    public static string Seconds(double? value) =>
        value is { } v ? v.ToString("0", CultureInfo.InvariantCulture) + " s" : "-";

    /// <summary>Letters, digits, <c>-</c> and <c>_</c> kept, anything else <c>_</c>: safe in a file name on any system.</summary>
    public static string FileSafe(string text) =>
        string.Concat(text.Select(c => char.IsLetterOrDigit(c) || c is '-' or '_' ? c : '_'));
}

/// <summary>Order statistics over a sample.</summary>
internal static class AuditStats
{
    /// <summary>Nearest rank over a sorted sample: the smallest value with at least <paramref name="p"/> of it at or below.</summary>
    public static double? Percentile(IReadOnlyList<double> sorted, double p) =>
        sorted.Count == 0 ? null : sorted[Math.Clamp((int)Math.Ceiling(p * sorted.Count) - 1, 0, sorted.Count - 1)];

    /// <summary>The middle value, or the mean of the two middle values; sorts <paramref name="values"/> in place.</summary>
    public static double? Median(List<double> values)
    {
        if (values.Count == 0)
        {
            return null;
        }

        values.Sort();
        var mid = values.Count / 2;
        return values.Count % 2 == 1 ? values[mid] : (values[mid - 1] + values[mid]) / 2;
    }
}
