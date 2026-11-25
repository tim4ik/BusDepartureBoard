using BusDepartureBoard.Domain;

namespace BusDepartureBoard.Engine.Tracking;

/// <summary>
/// The timetable of one trip as a function of distance: <see cref="DistanceAt"/> maps a time to the scheduled distance
/// along the pattern, and <see cref="TimeAt"/> is its inverse. Both live here so they share one reading of the stop times.
/// </summary>
public static class Schedule
{
    /// <summary>
    /// Where the timetable says the trip is at <paramref name="at"/>: 0 before the first departure, the last stop after the
    /// last arrival, the stop's distance while dwelling and linear in time between stops.
    /// </summary>
    public static double DistanceAt(Trip trip, Pattern pattern, DateTimeOffset at, TimeZoneInfo zone)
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
    /// When the timetable has the bus at distance <paramref name="meters"/> along the pattern.
    /// <list type="bullet">
    /// <item>Between stops: linear from the stop's departure to the next one's arrival.</item>
    /// <item>At a stop (within <paramref name="atStopMeters"/>): <paramref name="at"/>, clamped between the stop's arrival
    /// and departure, so a bus dwelling inside its scheduled dwell is on time.</item>
    /// <item>Before the first stop the first departure, at or past the last stop the last arrival.</item>
    /// </list>
    /// Zero-length segments (two stops projected to one point) are skipped.
    /// </summary>
    public static DateTimeOffset TimeAt(
        Trip trip, Pattern pattern, double meters, DateTimeOffset at, TimeZoneInfo zone, double atStopMeters = 30)
    {
        var times = trip.StopTimes;
        var distances = pattern.StopDistances;
        var count = Math.Min(times.Count, distances.Count);
        if (count == 0)
        {
            return at;
        }

        var start = ServiceTime.StartOfDay(trip.ServiceDate, zone);

        var nearest = -1;
        var nearestGap = atStopMeters;
        for (var i = 0; i < count; i++)
        {
            var gap = Math.Abs(distances[i] - meters);
            if (gap <= nearestGap)
            {
                nearest = i;
                nearestGap = gap;
            }
        }

        if (nearest >= 0)
        {
            var arrival = start.AddSeconds(times[nearest].ArrivalSeconds);
            var departure = start.AddSeconds(times[nearest].DepartureSeconds);
            return at < arrival ? arrival : at > departure ? departure : at;
        }

        if (meters < distances[0])
        {
            return start.AddSeconds(times[0].DepartureSeconds);
        }

        if (meters >= distances[count - 1])
        {
            return start.AddSeconds(times[count - 1].ArrivalSeconds);
        }

        for (var i = 0; i < count - 1; i++)
        {
            var span = distances[i + 1] - distances[i];
            if (span <= 0 || meters >= distances[i + 1])
            {
                continue;
            }

            var departs = times[i].DepartureSeconds;
            var seconds = departs + (meters - distances[i]) / span * (times[i + 1].ArrivalSeconds - departs);
            return start.AddSeconds(seconds);
        }

        return start.AddSeconds(times[count - 1].ArrivalSeconds);
    }
}
