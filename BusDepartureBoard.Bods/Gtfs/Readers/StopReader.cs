using System.IO.Compression;
using BusDepartureBoard.Domain;

namespace BusDepartureBoard.Bods.Gtfs.Readers;

/// <summary>stops.txt, all in memory (about 32,000 rows for Yorkshire).</summary>
internal static class StopReader
{
    /// <summary>
    /// Every stop with a usable position, and the ids of the boarding stops (not stations or entrances) inside
    /// <paramref name="box"/>.
    /// </summary>
    public static (Dictionary<string, Stop> Stops, HashSet<string> Scope) Read(ZipArchive zip, BoundingBox box)
    {
        var stops = new Dictionary<string, Stop>(StringComparer.Ordinal);
        var scope = new HashSet<string>(StringComparer.Ordinal);
        using var table = GtfsTable.OpenRequired(zip, "stops.txt");
        var id = table.RequiredColumn("stop_id", "stops.txt");
        var name = table.Column("stop_name");
        var latCol = table.RequiredColumn("stop_lat", "stops.txt");
        var lonCol = table.RequiredColumn("stop_lon", "stops.txt");
        var locationType = table.Column("location_type");
        while (table.Read())
        {
            if (!GtfsFormat.TryParseDouble(table.Span(latCol), out var lat) ||
                !GtfsFormat.TryParseDouble(table.Span(lonCol), out var lon))
            {
                continue;
            }

            var stopId = table.Text(id).Trim();
            stops[stopId] = new Stop(stopId, table.Text(name).Trim(), lat, lon);

            var type = table.Span(locationType).Trim();
            var isBoardingStop = type.IsEmpty || type is "0";
            if (isBoardingStop && box.Contains(lat, lon))
            {
                scope.Add(stopId);
            }
        }

        return (stops, scope);
    }
}
