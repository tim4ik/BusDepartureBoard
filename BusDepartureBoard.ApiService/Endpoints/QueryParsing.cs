using System.Globalization;

namespace BusDepartureBoard.ApiService.Endpoints;

/// <summary>Query-string values. Everything parses with the invariant culture: the host may use comma decimals.</summary>
internal static class QueryParsing
{
    /// <summary><c>lat,lon</c>.</summary>
    public static bool TryParseLatLon(string? s, out double lat, out double lon)
    {
        lat = lon = 0;
        var parts = s?.Split(',');
        return parts is { Length: 2 }
            && double.TryParse(parts[0], CultureInfo.InvariantCulture, out lat)
            && double.TryParse(parts[1], CultureInfo.InvariantCulture, out lon);
    }

    /// <summary><c>west,south,east,north</c> (minLon,minLat,maxLon,maxLat), the GeoJSON convention.</summary>
    public static bool TryParseBbox(string? s, out double west, out double south, out double east, out double north)
    {
        west = south = east = north = 0;
        var parts = s?.Split(',');
        return parts is { Length: 4 }
            && double.TryParse(parts[0], CultureInfo.InvariantCulture, out west)
            && double.TryParse(parts[1], CultureInfo.InvariantCulture, out south)
            && double.TryParse(parts[2], CultureInfo.InvariantCulture, out east)
            && double.TryParse(parts[3], CultureInfo.InvariantCulture, out north);
    }
}
