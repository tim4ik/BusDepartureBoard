using System.Globalization;

namespace BusDepartureBoard.Bods.Gtfs;

/// <summary>GTFS field parsing. Everything is culture-invariant: this machine uses comma decimals.</summary>
internal static class GtfsFormat
{
    /// <summary>
    /// Parses <c>H:MM:SS</c> or <c>HH:MM:SS</c> into seconds from the start of the service day. Hours of 24 or more are
    /// valid (a trip that runs past midnight). Blank or malformed input returns false.
    /// </summary>
    public static bool TryParseTime(ReadOnlySpan<char> text, out int seconds)
    {
        seconds = 0;
        text = text.Trim();
        var first = text.IndexOf(':');
        if (first <= 0)
        {
            return false;
        }

        var rest = text[(first + 1)..];
        var second = rest.IndexOf(':');
        if (second <= 0)
        {
            return false;
        }

        if (!int.TryParse(text[..first], NumberStyles.None, CultureInfo.InvariantCulture, out var h) ||
            !int.TryParse(rest[..second], NumberStyles.None, CultureInfo.InvariantCulture, out var m) ||
            !int.TryParse(rest[(second + 1)..], NumberStyles.None, CultureInfo.InvariantCulture, out var s) ||
            m > 59 || s > 59)
        {
            return false;
        }

        seconds = h * 3600 + m * 60 + s;
        return true;
    }

    public static bool TryParseDouble(ReadOnlySpan<char> text, out double value) =>
        double.TryParse(text.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out value);

    public static bool TryParseInt(ReadOnlySpan<char> text, out int value) =>
        int.TryParse(text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out value);

    /// <summary>Parses <c>YYYYMMDD</c>.</summary>
    public static bool TryParseDate(ReadOnlySpan<char> text, out DateOnly date) =>
        DateOnly.TryParseExact(text.Trim(), "yyyyMMdd", CultureInfo.InvariantCulture, DateTimeStyles.None, out date);
}
