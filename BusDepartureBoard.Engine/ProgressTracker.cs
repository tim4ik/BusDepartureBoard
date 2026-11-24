using BusDepartureBoard.Domain;

namespace BusDepartureBoard.Engine;

public enum ProgressKind
{
    /// <summary>First projection after a match.</summary>
    Seeded,

    /// <summary>On the route and further along than before.</summary>
    Advanced,

    /// <summary>On the route, at or up to the jitter allowance behind the last distance: the distance stays put.</summary>
    Held,

    /// <summary>On the route but further behind than the jitter allowance: ignored and counted.</summary>
    BackwardIgnored,

    /// <summary>Further than the off-route distance from every segment in the window.</summary>
    OffRoute,
}

/// <summary>
/// One tracker decision. <paramref name="RawAlongMeters"/> is where the ping projected, before the monotonic rule
/// (NaN when nothing projected); <paramref name="DistanceAlongMeters"/> is the distance the track keeps.
/// </summary>
public readonly record struct ProgressStep(
    ProgressKind Kind, double DistanceAlongMeters, double RawAlongMeters, double OffsetMeters);

/// <summary>
/// Pure functions of (distance, ping, pattern, options): they decide the new distance along the pattern and which stops
/// were crossed. The engine applies the result.
/// </summary>
public static class ProgressTracker
{
    /// <summary>
    /// The first projection after a match: within the seed window around the scheduled distance at the ping's time, else
    /// anywhere on the line. The schedule settles which end of a circular route the bus is at. Nothing before
    /// <paramref name="minAlongMeters"/> is considered: a vehicle back on a trip it let go of resumes from where it got to.
    /// </summary>
    public static ProgressStep Seed(
        Trip trip, Pattern pattern, VehiclePing ping, TimeZoneInfo zone, TrackingOptions options, double minAlongMeters = 0)
    {
        var end = pattern.Cumulative[^1];
        var scheduled = ScheduledDistance(trip, pattern, ping.RecordedAt, zone);
        var near = Polylines.ProjectWindow(
            pattern.Polyline, pattern.Cumulative, ping.Lat, ping.Lon,
            Math.Max(minAlongMeters, scheduled - options.SeedWindowMeters), scheduled + options.SeedWindowMeters);
        if (near is { } p && p.OffsetMeters <= options.OffRouteMeters)
        {
            return new ProgressStep(ProgressKind.Seeded, p.AlongMeters, p.AlongMeters, p.OffsetMeters);
        }

        var whole = (minAlongMeters > 0
                ? Polylines.ProjectWindow(pattern.Polyline, pattern.Cumulative, ping.Lat, ping.Lon, minAlongMeters, end)
                : null)
            ?? Polylines.Project(pattern.Polyline, pattern.Cumulative, ping.Lat, ping.Lon);
        return new ProgressStep(
            ProgressKind.Seeded, Math.Max(whole.AlongMeters, minAlongMeters), whole.AlongMeters, whole.OffsetMeters);
    }

    /// <summary>
    /// A later ping. <paramref name="distance"/> is the track's last distance and <paramref name="elapsedSeconds"/> the gap
    /// between the two pings' recorded-at times (never fetch times).
    /// </summary>
    public static ProgressStep Advance(
        double distance, double elapsedSeconds, VehiclePing ping, Pattern pattern, TrackingOptions options)
    {
        var end = pattern.Cumulative[^1];
        var min = Math.Max(0, distance - options.WindowBehindMeters);
        var max = Math.Min(end, distance + options.WindowAheadSpeedMetersPerSecond * Math.Max(0, elapsedSeconds)
            + options.WindowAheadBaseMeters);

        var projection = Polylines.ProjectWindow(
            pattern.Polyline, pattern.Cumulative, ping.Lat, ping.Lon, min, max, ping.Bearing,
            bearingToleranceDegrees: options.BearingToleranceDegrees);

        if (projection is not { } p || p.OffsetMeters > options.OffRouteMeters)
        {
            // A bus standing still often goes on reporting its last heading, or 0, which can rule out every segment
            // around it. Bearing aside, a ping on the route right where the track already is has not moved: hold.
            if (ping.Bearing is not null)
            {
                var still = Polylines.ProjectWindow(pattern.Polyline, pattern.Cumulative, ping.Lat, ping.Lon, min, max);
                if (still is { } s && s.OffsetMeters <= options.OffRouteMeters
                    && Math.Abs(s.AlongMeters - distance) <= options.BackwardJitterMeters)
                {
                    return new ProgressStep(ProgressKind.Held, distance, s.AlongMeters, s.OffsetMeters);
                }
            }

            // Out of the window. A ping that is on the route but far behind it is a backward jump, not off-route. A
            // window that starts at 0 has nothing behind it.
            var behind = min > 0
                ? Polylines.ProjectWindow(
                    pattern.Polyline, pattern.Cumulative, ping.Lat, ping.Lon, 0, min, ping.Bearing,
                    bearingToleranceDegrees: options.BearingToleranceDegrees)
                : null;
            if (behind is { } b && b.OffsetMeters <= options.OffRouteMeters && b.AlongMeters < distance - options.BackwardJitterMeters)
            {
                return new ProgressStep(ProgressKind.BackwardIgnored, distance, b.AlongMeters, b.OffsetMeters);
            }

            return new ProgressStep(
                ProgressKind.OffRoute, distance, projection?.AlongMeters ?? double.NaN, projection?.OffsetMeters ?? double.NaN);
        }

        if (p.AlongMeters >= distance)
        {
            return new ProgressStep(ProgressKind.Advanced, p.AlongMeters, p.AlongMeters, p.OffsetMeters);
        }

        var kind = p.AlongMeters >= distance - options.BackwardJitterMeters ? ProgressKind.Held : ProgressKind.BackwardIgnored;
        return new ProgressStep(kind, distance, p.AlongMeters, p.OffsetMeters);
    }

    /// <summary>
    /// Where the timetable says the trip is at <paramref name="at"/>: 0 before the first departure, the last stop after the
    /// last arrival, the stop's distance while dwelling and linear in time between stops.
    /// </summary>
    public static double ScheduledDistance(Trip trip, Pattern pattern, DateTimeOffset at, TimeZoneInfo zone)
    {
        var times = trip.StopTimes;
        var distances = pattern.StopDistances;
        var count = Math.Min(times.Count, distances.Count);
        if (count == 0)
        {
            return 0;
        }

        var seconds = (at - ServiceTime.StartOfDay(trip.ServiceDate, zone)).TotalSeconds;
        if (seconds <= times[0].DepartureSeconds)
        {
            return 0;
        }

        if (seconds >= times[count - 1].ArrivalSeconds)
        {
            return distances[count - 1];
        }

        for (var i = 0; i < count - 1; i++)
        {
            if (seconds >= times[i + 1].ArrivalSeconds)
            {
                continue;
            }

            var departs = times[i].DepartureSeconds;
            if (seconds <= departs)
            {
                return distances[i];
            }

            var span = times[i + 1].ArrivalSeconds - departs;
            return span <= 0 ? distances[i + 1] : distances[i] + (seconds - departs) / span * (distances[i + 1] - distances[i]);
        }

        return distances[count - 1];
    }

    /// <summary>
    /// The stops whose distance lies in <c>(from, to]</c> as a range of indexes into the pattern's stops. The first stop
    /// (distance 0) is never crossed: nothing is observed before it.
    /// </summary>
    public static Range StopsCrossed(Pattern pattern, double from, double to)
    {
        var distances = pattern.StopDistances;
        if (to <= from)
        {
            return 0..0;
        }

        var first = FirstAbove(distances, from);
        var after = FirstAbove(distances, to);
        return first..after;
    }

    /// <summary>Index of the first distance greater than <paramref name="value"/> (the list is non-decreasing).</summary>
    private static int FirstAbove(IReadOnlyList<double> distances, double value)
    {
        int lo = 0, hi = distances.Count;
        while (lo < hi)
        {
            var mid = (lo + hi) >>> 1;
            if (distances[mid] <= value)
            {
                lo = mid + 1;
            }
            else
            {
                hi = mid;
            }
        }

        return lo;
    }
}
