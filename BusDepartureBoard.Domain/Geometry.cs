using System.Diagnostics;

namespace BusDepartureBoard.Domain;

/// <summary>Where a point lands on a polyline: the segment, the distance along the line, and how far off it is.</summary>
public readonly record struct PolylineProjection(int Segment, double AlongMeters, double OffsetMeters);

/// <summary>
/// Restricts a projection to segments heading within <paramref name="ToleranceDegrees"/> of <paramref name="Degrees"/>
/// (clockwise from north).
/// </summary>
public readonly record struct BearingFilter(double Degrees, double ToleranceDegrees)
{
    /// <summary>A filter for a reported bearing; null (no filter) when the vehicle reported none.</summary>
    public static BearingFilter? From(double? degrees, double toleranceDegrees) =>
        degrees is { } d ? new BearingFilter(d, toleranceDegrees) : null;
}

/// <summary>
/// Pure planar geometry on [lat, lon] polylines, accurate to well under a metre at city scale. Distances are metres.
/// Shared by the GTFS loader (stop distances along a pattern) and the progress tracker (vehicle distance along a pattern).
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

    /// <summary>
    /// Projects a point onto the line, looking only at segments that overlap
    /// <c>[<paramref name="minAlongMeters"/>, <paramref name="maxAlongMeters"/>]</c>. With a <paramref name="bearing"/>
    /// filter, segments heading outside it are skipped; null means no bearing is known, so the check is skipped rather than
    /// failing. Among the
    /// remaining segments the nearest wins, and where a loop passes the same place twice the earliest one within
    /// <paramref name="toleranceMeters"/> of it. The distance along is clamped into the window. Null when no segment
    /// qualifies. Allocation-free.
    /// </summary>
    public static PolylineProjection? ProjectWindow(
        IReadOnlyList<(double Lat, double Lon)> line,
        double[] cumulative,
        double lat,
        double lon,
        double minAlongMeters,
        double maxAlongMeters,
        BearingFilter? bearing = null,
        double toleranceMeters = 15)
    {
        if (line.Count < 2 || maxAlongMeters < minAlongMeters)
        {
            return null;
        }

        var cosLat = Math.Cos(lat * Math.PI / 180.0);
        var nearest = double.PositiveInfinity;
        for (var i = 0; i < line.Count - 1; i++)
        {
            if (!Eligible(line, cumulative, i, minAlongMeters, maxAlongMeters, bearing, cosLat))
            {
                continue;
            }

            nearest = Math.Min(nearest, InWindow(line, cumulative, i, lat, lon, cosLat, minAlongMeters, maxAlongMeters).OffsetMeters);
        }

        if (double.IsPositiveInfinity(nearest))
        {
            return null;
        }

        var limit = nearest + toleranceMeters;
        for (var i = 0; i < line.Count - 1; i++)
        {
            if (!Eligible(line, cumulative, i, minAlongMeters, maxAlongMeters, bearing, cosLat))
            {
                continue;
            }

            var candidate = InWindow(line, cumulative, i, lat, lon, cosLat, minAlongMeters, maxAlongMeters);
            if (candidate.OffsetMeters <= limit)
            {
                return candidate;
            }
        }

        throw new UnreachableException(); // the segment that set `nearest` always passes the test above
    }

    /// <summary>Projection onto only the part of the segment that lies inside the window, so the offset is a real distance to it.</summary>
    private static PolylineProjection InWindow(
        IReadOnlyList<(double Lat, double Lon)> line, double[] cumulative, int segment, double lat, double lon, double cosLat,
        double minAlong, double maxAlong)
    {
        var length = cumulative[segment + 1] - cumulative[segment];
        var lowT = length <= 0 ? 0 : Math.Clamp((minAlong - cumulative[segment]) / length, 0, 1);
        var highT = length <= 0 ? 1 : Math.Clamp((maxAlong - cumulative[segment]) / length, 0, 1);
        return ProjectOntoSegment(line, cumulative, segment, lat, lon, cosLat, lowT, highT);
    }

    private static bool Eligible(
        IReadOnlyList<(double Lat, double Lon)> line, double[] cumulative, int segment,
        double minAlong, double maxAlong, BearingFilter? bearing, double cosLat)
    {
        if (cumulative[segment + 1] < minAlong || cumulative[segment] > maxAlong)
        {
            return false;
        }

        if (bearing is not { } b)
        {
            return true;
        }

        var dx = (line[segment + 1].Lon - line[segment].Lon) * cosLat;
        var dy = line[segment + 1].Lat - line[segment].Lat;
        if (dx == 0 && dy == 0)
        {
            return true; // a zero-length segment has no heading
        }

        var heading = Math.Atan2(dx, dy) * 180.0 / Math.PI;
        var difference = Math.Abs((heading - b.Degrees + 540.0) % 360.0 - 180.0);
        return difference <= b.ToleranceDegrees;
    }

    /// <summary>The point <paramref name="alongMeters"/> from the start of the line, clamped to its ends.</summary>
    public static (double Lat, double Lon) PointAt(
        IReadOnlyList<(double Lat, double Lon)> line, double[] cumulative, double alongMeters)
    {
        if (line.Count == 0)
        {
            throw new ArgumentException("A polyline needs at least one point.", nameof(line));
        }

        if (line.Count == 1 || alongMeters <= 0)
        {
            return line[0];
        }

        if (alongMeters >= cumulative[^1])
        {
            return line[^1];
        }

        int lo = 0, hi = line.Count - 1; // cumulative[lo] <= along < cumulative[hi]
        while (hi - lo > 1)
        {
            var mid = (lo + hi) >>> 1;
            if (cumulative[mid] <= alongMeters)
            {
                lo = mid;
            }
            else
            {
                hi = mid;
            }
        }

        var length = cumulative[hi] - cumulative[lo];
        var t = length <= 0 ? 0 : (alongMeters - cumulative[lo]) / length;
        return (line[lo].Lat + t * (line[hi].Lat - line[lo].Lat), line[lo].Lon + t * (line[hi].Lon - line[lo].Lon));
    }

    /// <summary>Projection onto one segment, in a local frame centred on the point so the point is the origin.</summary>
    private static PolylineProjection ProjectOntoSegment(
        IReadOnlyList<(double Lat, double Lon)> line, double[] cumulative, int segment, double lat, double lon, double cosLat,
        double lowT = 0, double highT = 1)
    {
        var ax = (line[segment].Lon - lon) * cosLat * MetersPerDegree;
        var ay = (line[segment].Lat - lat) * MetersPerDegree;
        var bx = (line[segment + 1].Lon - lon) * cosLat * MetersPerDegree;
        var by = (line[segment + 1].Lat - lat) * MetersPerDegree;
        var dx = bx - ax;
        var dy = by - ay;
        var lengthSquared = dx * dx + dy * dy;
        var t = lengthSquared <= 0 ? 0 : Math.Clamp(-(ax * dx + ay * dy) / lengthSquared, lowT, highT);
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
        IReadOnlyList<(double Lat, double Lon)> stops) =>
        StopDistances(line, CumulativeMeters(line), stops);

    /// <summary>As above, for a caller that already holds the line's cumulative distances.</summary>
    public static double[] StopDistances(
        IReadOnlyList<(double Lat, double Lon)> line,
        double[] cumulative,
        IReadOnlyList<(double Lat, double Lon)> stops)
    {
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
