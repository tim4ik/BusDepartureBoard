using System.Security.Cryptography;
using System.Text;
using BusDepartureBoard.Domain;

namespace BusDepartureBoard.Bods.Gtfs;

/// <summary>
/// Turns a <see cref="GtfsFeed"/> into an immutable <see cref="Network"/>: stop times in service-day seconds, patterns
/// deduplicated on (stop sequence, shape), trips for the day before, the day itself and the day after, and the two
/// indexes the engine reads (departures by stop, trips by origin).
/// </summary>
internal static class NetworkBuilder
{
    /// <summary>A trip from the previous service date matters only if it runs past this many seconds (24:00).</summary>
    internal const int PreviousDayTailSeconds = 24 * 3600;

    /// <summary>A trip from the next service date matters only if it starts before this (06:00): early runs.</summary>
    internal const int NextDayEarlyRunSeconds = 6 * 3600;

    private sealed record BuiltTrip(GtfsTripRecord Record, TripStopTime[] Times, string PatternId, string Headsign);

    public static Network Build(GtfsFeed feed, DateOnly serviceDate, TimeZoneInfo zone, string version)
    {
        var patterns = new Dictionary<string, Pattern>(StringComparer.Ordinal);
        var built = new List<BuiltTrip>(feed.Trips.Count);

        foreach (var record in feed.Trips)
        {
            var times = BuildStopTimes(record);
            if (times is null)
            {
                continue;
            }

            var pattern = GetOrAddPattern(patterns, feed, record, times);
            var headsign = record.Headsign.Length > 0
                ? record.Headsign
                : feed.Stops.TryGetValue(times[^1].StopAtcoCode, out var last) ? last.Name : "";
            built.Add(new BuiltTrip(record, times, pattern.Id, headsign));
        }

        var trips = new Dictionary<TripRef, Trip>();
        var schedule = new Dictionary<string, List<ScheduledDeparture>>(StringComparer.Ordinal);
        var origins = new Dictionary<OriginKey, List<TripRef>>();
        var usedStops = new HashSet<string>(feed.ScopeStops, StringComparer.Ordinal);

        foreach (var date in new[] { serviceDate.AddDays(-1), serviceDate, serviceDate.AddDays(1) })
        {
            var midnight = new ServiceTime(date, 0).ToUtc(zone);

            foreach (var b in built)
            {
                var first = b.Times[0].DepartureSeconds;
                var end = b.Times[^1].ArrivalSeconds;
                if (!feed.Calendar.IsActive(b.Record.ServiceId, date) ||
                    (date < serviceDate && end < PreviousDayTailSeconds) ||
                    (date > serviceDate && first >= NextDayEarlyRunSeconds))
                {
                    continue;
                }

                var trip = new Trip(
                    "bods:" + b.Record.TripId, b.Record.Operator, b.Record.Line, b.Record.DirectionId,
                    b.Headsign, b.Record.BlockId, b.Record.VehicleJourneyCode, b.PatternId, date, b.Times);
                var tripRef = new TripRef(trip.TripId, date);
                trips[tripRef] = trip;

                for (var i = 0; i < b.Times.Length; i++)
                {
                    var stopTime = b.Times[i];
                    usedStops.Add(stopTime.StopAtcoCode);
                    if (!stopTime.CanBoard || !feed.ScopeStops.Contains(stopTime.StopAtcoCode))
                    {
                        continue;
                    }

                    if (!schedule.TryGetValue(stopTime.StopAtcoCode, out var list))
                    {
                        schedule[stopTime.StopAtcoCode] = list = [];
                    }

                    list.Add(new ScheduledDeparture(trip, i, midnight.AddSeconds(stopTime.DepartureSeconds)));
                }

                var originKey = new OriginKey(trip.Operator, trip.Line, b.Times[0].StopAtcoCode,
                    midnight.AddSeconds(first));
                if (!origins.TryGetValue(originKey, out var refs))
                {
                    origins[originKey] = refs = [];
                }

                refs.Add(tripRef);
            }
        }

        var scheduleByStop = new Dictionary<string, ScheduledDeparture[]>(schedule.Count, StringComparer.Ordinal);
        foreach (var (stop, list) in schedule)
        {
            var array = list.ToArray();
            // Time order, then trip id, so output is stable across loads.
            Array.Sort(array, static (x, y) =>
            {
                var c = x.At.CompareTo(y.At);
                return c != 0 ? c : string.CompareOrdinal(x.Trip.TripId, y.Trip.TripId);
            });
            scheduleByStop[stop] = array;
        }

        return new Network
        {
            Version = version,
            ServiceDate = serviceDate,
            SourceFileDate = feed.FileDate,
            Stops = usedStops.Where(feed.Stops.ContainsKey).ToDictionary(s => s, s => feed.Stops[s], StringComparer.Ordinal),
            ScopeStops = feed.ScopeStops,
            Operators = feed.Operators,
            Patterns = patterns,
            Trips = trips,
            ScheduleByStop = scheduleByStop,
            TripsByOrigin = origins.ToDictionary(kv => kv.Key, kv => (IReadOnlyList<TripRef>)kv.Value),
        };
    }

    /// <summary>
    /// Sorts rows by sequence and fills the times. A blank arrival or departure copies the other; a stop with neither is
    /// interpolated linearly by position between its neighbours and is not a timepoint. Returns null if the trip has
    /// fewer than two stops or no times at all.
    /// </summary>
    internal static TripStopTime[]? BuildStopTimes(GtfsTripRecord record)
    {
        var rows = record.Rows.OrderBy(r => r.Sequence).ToArray();
        if (rows.Length < 2)
        {
            return null;
        }

        var arrival = new int[rows.Length];
        var departure = new int[rows.Length];
        var known = new bool[rows.Length];
        for (var i = 0; i < rows.Length; i++)
        {
            var a = rows[i].Arrival;
            var d = rows[i].Departure;
            arrival[i] = a >= 0 ? a : d;
            departure[i] = d >= 0 ? d : a;
            known[i] = a >= 0 || d >= 0;
        }

        var firstKnown = Array.IndexOf(known, true);
        if (firstKnown < 0)
        {
            return null;
        }

        var lastKnown = Array.LastIndexOf(known, true);
        for (var i = 0; i < firstKnown; i++)
        {
            arrival[i] = departure[i] = arrival[firstKnown];
        }

        for (var i = lastKnown + 1; i < rows.Length; i++)
        {
            arrival[i] = departure[i] = departure[lastKnown];
        }

        var previous = firstKnown;
        for (var i = firstKnown + 1; i <= lastKnown; i++)
        {
            if (!known[i])
            {
                continue;
            }

            for (var gap = previous + 1; gap < i; gap++)
            {
                var fraction = (double)(gap - previous) / (i - previous);
                var time = (int)Math.Round(departure[previous] + fraction * (arrival[i] - departure[previous]));
                arrival[gap] = departure[gap] = time;
            }

            previous = i;
        }

        var times = new TripStopTime[rows.Length];
        for (var i = 0; i < rows.Length; i++)
        {
            times[i] = new TripStopTime(
                rows[i].StopId,
                arrival[i],
                departure[i],
                IsTimepoint: known[i] && rows[i].IsTimepoint,
                CanBoard: rows[i].PickupType != 1 && i < rows.Length - 1);
        }

        return times;
    }

    private static Pattern GetOrAddPattern(
        Dictionary<string, Pattern> patterns, GtfsFeed feed, GtfsTripRecord record, TripStopTime[] times)
    {
        var shape = record.ShapeId is { } id && feed.Shapes.TryGetValue(id, out var points) ? points : null;
        var key = string.Join(',', times.Select(t => t.StopAtcoCode)) + "|" + (shape is null ? "" : record.ShapeId);
        var patternId = "p" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(key)))[..12].ToLowerInvariant();
        if (patterns.TryGetValue(patternId, out var existing))
        {
            return existing;
        }

        var stopIds = times.Select(t => t.StopAtcoCode).ToArray();
        var stopPoints = stopIds.Select(s => (feed.Stops[s].Lat, feed.Stops[s].Lon)).ToArray();
        // No shape: straight lines between stops. Stop distances then fall out as the running length.
        IReadOnlyList<(double Lat, double Lon)> polyline = shape ?? stopPoints;
        var pattern = new Pattern(patternId, stopIds, polyline, Polylines.StopDistances(polyline, stopPoints));
        patterns[patternId] = pattern;
        return pattern;
    }
}
