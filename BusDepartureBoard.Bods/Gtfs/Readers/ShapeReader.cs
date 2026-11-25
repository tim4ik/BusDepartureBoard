using System.IO.Compression;

namespace BusDepartureBoard.Bods.Gtfs.Readers;

/// <summary>shapes.txt is 790 MB for Yorkshire, so only the shapes the kept trips use are collected.</summary>
internal static class ShapeReader
{
    public static Dictionary<string, (double Lat, double Lon)[]> Read(
        ZipArchive zip, IEnumerable<string> shapeIds, CancellationToken ct)
    {
        var needed = new Dictionary<string, List<(int Seq, double Lat, double Lon)>>(StringComparer.Ordinal);
        foreach (var id in shapeIds)
        {
            needed.TryAdd(id, []);
        }

        var result = new Dictionary<string, (double, double)[]>(StringComparer.Ordinal);
        if (needed.Count == 0)
        {
            return result;
        }

        using var table = GtfsTable.Open(zip, "shapes.txt");
        if (table is null)
        {
            return result;
        }

        var lookup = needed.GetAlternateLookup<ReadOnlySpan<char>>();
        var idCol = table.RequiredColumn("shape_id", "shapes.txt");
        var latCol = table.RequiredColumn("shape_pt_lat", "shapes.txt");
        var lonCol = table.RequiredColumn("shape_pt_lon", "shapes.txt");
        var seqCol = table.RequiredColumn("shape_pt_sequence", "shapes.txt");

        while (table.Read(ct))
        {
            if (lookup.TryGetValue(table.Span(idCol), out var points) &&
                GtfsFormat.TryParseInt(table.Span(seqCol), out var seq) &&
                GtfsFormat.TryParseDouble(table.Span(latCol), out var lat) &&
                GtfsFormat.TryParseDouble(table.Span(lonCol), out var lon))
            {
                points.Add((seq, lat, lon));
            }
        }

        foreach (var (id, points) in needed)
        {
            // A one-point shape is no use; the pattern falls back to straight lines between stops.
            if (ToPolyline(points) is { } line)
            {
                result[id] = line;
            }
        }

        return result;
    }

    /// <summary>Points in sequence order with consecutive duplicates dropped, or null when fewer than two remain.</summary>
    private static (double, double)[]? ToPolyline(List<(int Seq, double Lat, double Lon)> points)
    {
        if (points.Count < 2)
        {
            return null;
        }

        points.Sort((x, y) => x.Seq.CompareTo(y.Seq));
        var line = new List<(double, double)>(points.Count);
        foreach (var (_, lat, lon) in points)
        {
            // The feed repeats points.
            if (line.Count == 0 || line[^1] != (lat, lon))
            {
                line.Add((lat, lon));
            }
        }

        return line.Count >= 2 ? [.. line] : null;
    }
}
