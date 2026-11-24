using System.Diagnostics;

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
    /// A projection that lands behind <paramref name="minAlongMeters"/> is not a move forward, so those count only when
    /// no segment lands forward of it. Allocation-free: it runs once per vehicle per tick.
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
        var forwardFloor = minAlongMeters - toleranceMeters;

        // Pass 1: how close the nearest forward segment is, and the nearest one behind as a last resort.
        double nearestForward = double.PositiveInfinity, nearestBehind = double.PositiveInfinity;
        for (var i = 0; i < line.Count - 1; i++)
        {
            if (cumulative[i + 1] < minAlongMeters)
            {
                continue;
            }

            var candidate = ProjectOntoSegment(line, cumulative, i, lat, lon, cosLat);
            if (candidate.AlongMeters >= forwardFloor)
            {
                nearestForward = Math.Min(nearestForward, candidate.OffsetMeters);
            }
            else
            {
                nearestBehind = Math.Min(nearestBehind, candidate.OffsetMeters);
            }
        }

        var useForward = !double.IsPositiveInfinity(nearestForward);
        if (!useForward && double.IsPositiveInfinity(nearestBehind))
        {
            // minAlong is past the end of the line: stay at the end.
            var last = line[^1];
            return new PolylineProjection(line.Count - 2, cumulative[^1], DistanceMeters(last.Lat, last.Lon, lat, lon));
        }

        // Pass 2: the earliest segment in the chosen group that is within tolerance of its nearest.
        var limit = (useForward ? nearestForward : nearestBehind) + toleranceMeters;
        for (var i = 0; i < line.Count - 1; i++)
        {
            if (cumulative[i + 1] < minAlongMeters)
            {
                continue;
            }

            var candidate = ProjectOntoSegment(line, cumulative, i, lat, lon, cosLat);
            if ((candidate.AlongMeters >= forwardFloor) == useForward && candidate.OffsetMeters <= limit)
            {
                return candidate with { AlongMeters = Math.Max(candidate.AlongMeters, minAlongMeters) };
            }
        }

        // The segment that set the nearest distance always passes the test above.
        throw new UnreachableException();
    }

    /// <summary>Projection onto one segment, in a local frame centred on the point so the point is the origin.</summary>
    private static PolylineProjection ProjectOntoSegment(
        IReadOnlyList<(double Lat, double Lon)> line, double[] cumulative, int segment, double lat, double lon, double cosLat)
    {
        var ax = (line[segment].Lon - lon) * cosLat * MetersPerDegree;
        var ay = (line[segment].Lat - lat) * MetersPerDegree;
        var bx = (line[segment + 1].Lon - lon) * cosLat * MetersPerDegree;
        var by = (line[segment + 1].Lat - lat) * MetersPerDegree;
        var dx = bx - ax;
        var dy = by - ay;
        var lengthSquared = dx * dx + dy * dy;
        var t = lengthSquared <= 0 ? 0 : Math.Clamp(-(ax * dx + ay * dy) / lengthSquared, 0, 1);
        var px = ax + t * dx;
        var py = ay + t * dy;
        var along = cumulative[segment] + t * (cumulative[segment + 1] - cumulative[segment]);
        return new PolylineProjection(segment, along, Math.Sqrt(px * px + py * py));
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
