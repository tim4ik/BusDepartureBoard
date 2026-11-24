namespace BusDepartureBoard.Domain;

/// <summary>Where a point lands on a polyline: the segment, the distance along the line, and how far off it is.</summary>
public readonly record struct PolylineProjection(int Segment, double AlongMeters, double OffsetMeters);

/// <summary>
/// Pure planar geometry on [lat, lon] polylines, accurate to well under a metre at city scale. Distances are metres.
/// Shared by the GTFS loader (stop distances along a pattern) and the Block 4 tracker (vehicle distance along a pattern).
/// </summary>
public static class Polylines
{
    private const double EarthRadiusMeters = 6_371_008.8;
    private const double MetersPerDegree = EarthRadiusMeters * Math.PI / 180.0;

    /// <summary>Local equirectangular distance; good for the short hops between shape points and stops.</summary>
    public static double DistanceMeters(double lat1, double lon1, double lat2, double lon2)
    {
        var cosLat = Math.Cos((lat1 + lat2) * 0.5 * Math.PI / 180.0);
        var dx = (lon2 - lon1) * cosLat * MetersPerDegree;
        var dy = (lat2 - lat1) * MetersPerDegree;
        return Math.Sqrt(dx * dx + dy * dy);
    }

    /// <summary>Distance from the start of the line to each vertex; the first entry is 0.</summary>
    public static double[] CumulativeMeters(IReadOnlyList<(double Lat, double Lon)> line)
    {
        var cumulative = new double[line.Count];
        for (var i = 1; i < line.Count; i++)
        {
            cumulative[i] = cumulative[i - 1] +
                DistanceMeters(line[i - 1].Lat, line[i - 1].Lon, line[i].Lat, line[i].Lon);
        }

        return cumulative;
    }

    /// <summary>
    /// Projects a point onto the nearest part of the line at or after <paramref name="minAlongMeters"/>. When several
    /// segments are about equally close (a loop that passes the same place twice) the earliest one wins, within
    /// <paramref name="toleranceMeters"/>, so the result moves forward along the route instead of jumping ahead.
    /// </summary>
    public static PolylineProjection Project(
        IReadOnlyList<(double Lat, double Lon)> line,
        double[] cumulative,
        double lat,
        double lon,
        double minAlongMeters = 0,
        double toleranceMeters = 15)
    {
        if (line.Count == 0)
        {
            throw new ArgumentException("A polyline needs at least one point.", nameof(line));
        }

        if (line.Count == 1)
        {
            return new PolylineProjection(0, 0, DistanceMeters(line[0].Lat, line[0].Lon, lat, lon));
        }

        var cosLat = Math.Cos(lat * Math.PI / 180.0);
        // A projection that lands behind minAlong is not a move forward; keep those only as a last resort.
        var forward = new List<PolylineProjection>();
        var behind = new List<PolylineProjection>();

        for (var i = 0; i < line.Count - 1; i++)
        {
            if (cumulative[i + 1] < minAlongMeters)
            {
                continue;
            }

            // Segment in a local frame centred on the point, so the point is the origin.
            var ax = (line[i].Lon - lon) * cosLat * MetersPerDegree;
            var ay = (line[i].Lat - lat) * MetersPerDegree;
            var bx = (line[i + 1].Lon - lon) * cosLat * MetersPerDegree;
            var by = (line[i + 1].Lat - lat) * MetersPerDegree;
            var dx = bx - ax;
            var dy = by - ay;
            var lengthSquared = dx * dx + dy * dy;
            var t = lengthSquared <= 0 ? 0 : Math.Clamp(-(ax * dx + ay * dy) / lengthSquared, 0, 1);
            var px = ax + t * dx;
            var py = ay + t * dy;
            var offset = Math.Sqrt(px * px + py * py);
            var along = cumulative[i] + t * (cumulative[i + 1] - cumulative[i]);

            var candidate = new PolylineProjection(i, Math.Max(along, minAlongMeters), offset);
            (along >= minAlongMeters - toleranceMeters ? forward : behind).Add(candidate);
        }

        var candidates = forward.Count > 0 ? forward : behind;
        var best = candidates.Count == 0 ? 0 : candidates.Min(c => c.OffsetMeters);

        if (candidates.Count == 0)
        {
            // minAlong is past the end of the line: stay at the end.
            var last = line[^1];
            return new PolylineProjection(line.Count - 2, cumulative[^1],
                DistanceMeters(last.Lat, last.Lon, lat, lon));
        }

        foreach (var candidate in candidates)
        {
            if (candidate.OffsetMeters <= best + toleranceMeters)
            {
                return candidate;
            }
        }

        return candidates[0]; // unreachable: the best candidate always satisfies the test
    }

    /// <summary>
    /// Distance along the line of each stop, in order. Each stop projects at or after the previous one, so the result
    /// never decreases even when the route doubles back.
    /// </summary>
    public static double[] StopDistances(
        IReadOnlyList<(double Lat, double Lon)> line,
        IReadOnlyList<(double Lat, double Lon)> stops)
    {
        var cumulative = CumulativeMeters(line);
        var distances = new double[stops.Count];
        var previous = 0.0;
        for (var i = 0; i < stops.Count; i++)
        {
            var projection = Project(line, cumulative, stops[i].Lat, stops[i].Lon, previous);
            distances[i] = projection.AlongMeters;
            previous = projection.AlongMeters;
        }

        return distances;
    }
}
