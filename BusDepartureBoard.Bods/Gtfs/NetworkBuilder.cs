using System.Security.Cryptography;
using System.Text;
using BusDepartureBoard.Domain;

namespace BusDepartureBoard.Bods.Gtfs;

/// <summary>
/// Turns a <see cref="GtfsFeed"/> into an immutable <see cref="Network"/>: stop times in service-day seconds, patterns
/// deduplicated on (stop sequence, shape), trips for the <see cref="ServiceWindow"/>, and the two indexes the engine
/// reads (departures by stop, trips by origin), and the next-trip links of <see cref="BlockLinks"/>.
/// </summary>
internal static class NetworkBuilder
{
    /// <summary>A trip with its stop times resolved: one per GTFS trip, shared by every date it runs on.</summary>
    private sealed record BuiltTrip(GtfsTripRecord Record, TripStopTime[] Times, string PatternId, string Headsign)
    {
        public int FirstDepartureSeconds => Times[0].DepartureSeconds;
        public int LastArrivalSeconds => Times[^1].ArrivalSeconds;
    }

    public static Network Build(
        GtfsFeed feed, ServiceWindow window, TimeZoneInfo zone, string version, BlockLinkOptions blockLinks)
    {
        var patterns = new Dictionary<string, Pattern>(StringComparer.Ordinal);
        var built = BuildTrips(feed, patterns);

        var indexes = new Indexes(feed);
        foreach (var date in window.Dates)
        {
            var dayStart = ServiceTime.StartOfDay(date, zone);
            foreach (var trip in built)
            {
                if (feed.Calendar.IsActive(trip.Record.ServiceId, date) &&
                    window.Wants(date, trip.FirstDepartureSeconds, trip.LastArrivalSeconds))
                {
                    indexes.Add(trip, date, dayStart);
                }
            }
        }

        var stops = indexes.UsedStopsWithDetails();
        return new Network
        {
            Version = version,
            ServiceDate = window.Current,
            SourceFileDate = feed.FileDate,
            Stops = stops,
            ScopeStops = feed.ScopeStops,
            Operators = feed.Operators,
            Patterns = patterns,
            Trips = indexes.Trips,
            ScheduleByStop = indexes.SortedSchedule(),
            TripsByOrigin = indexes.Origins.ToDictionary(kv => kv.Key, kv => (IReadOnlyList<TripRef>)kv.Value),
            TripsByLineDeparture = indexes.LineDepartures.ToDictionary(kv => kv.Key, kv => (IReadOnlyList<TripRef>)kv.Value),
            NextInBlock = BlockLinks.Build(indexes.Trips.Values, stops, zone, blockLinks),
        };
    }

    private static List<BuiltTrip> BuildTrips(GtfsFeed feed, Dictionary<string, Pattern> patterns)
    {
        var built = new List<BuiltTrip>(feed.Trips.Count);
        foreach (var record in feed.Trips)
        {
            var times = StopTimeInterpolator.Build(record.Rows);
            if (times is null)
            {
                continue;
            }

            var pattern = GetOrAddPattern(patterns, feed, record, times);
            built.Add(new BuiltTrip(record, times, pattern.Id, HeadsignFor(feed, record, times)));
        }

        return built;
    }

    /// <summary>The trip's own headsign, else the name of its last stop.</summary>
    private static string HeadsignFor(GtfsFeed feed, GtfsTripRecord record, TripStopTime[] times) =>
        record.Headsign.Length > 0 ? record.Headsign
        : feed.Stops.TryGetValue(times[^1].StopAtcoCode, out var last) ? last.Name
        : "";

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
        var cumulative = Polylines.CumulativeMeters(polyline);
        var pattern = new Pattern(
            patternId, stopIds, polyline, Polylines.StopDistances(polyline, cumulative, stopPoints), cumulative);
        patterns[patternId] = pattern;
        return pattern;
    }

    /// <summary>Collects the trips of each date and the two lookups the engine needs.</summary>
    private sealed class Indexes(GtfsFeed feed)
    {
        private readonly Dictionary<string, List<ScheduledDeparture>> _schedule = new(StringComparer.Ordinal);
        private readonly HashSet<string> _usedStops = new(feed.ScopeStops, StringComparer.Ordinal);

        public Dictionary<TripRef, Trip> Trips { get; } = [];
        public Dictionary<OriginKey, List<TripRef>> Origins { get; } = [];
        public Dictionary<LineDepartureKey, List<TripRef>> LineDepartures { get; } = [];

        public void Add(BuiltTrip built, DateOnly date, DateTimeOffset dayStart)
        {
            var record = built.Record;
            var trip = new Trip(
                TripId: GtfsTripId.From(record.TripId),
                Operator: record.Operator,
                Line: record.Line,
                Direction: TravelDirections.FromGtfs(record.DirectionId),
                Headsign: built.Headsign,
                BlockId: record.BlockId,
                VehicleJourneyCode: record.VehicleJourneyCode,
                PatternId: built.PatternId,
                ServiceDate: date,
                StopTimes: built.Times);
            var tripRef = trip.Ref;
            Trips[tripRef] = trip;

            AddDepartures(trip, dayStart);

            var departure = dayStart.AddSeconds(built.FirstDepartureSeconds);
            var originKey = new OriginKey(trip.Operator, trip.Line, built.Times[0].StopAtcoCode, departure);
            if (!Origins.TryGetValue(originKey, out var refs))
            {
                Origins[originKey] = refs = [];
            }

            refs.Add(tripRef);

            var lineKey = new LineDepartureKey(trip.Operator, trip.Line, departure);
            if (!LineDepartures.TryGetValue(lineKey, out var byLine))
            {
                LineDepartures[lineKey] = byLine = [];
            }

            byLine.Add(tripRef);
        }

        private void AddDepartures(Trip trip, DateTimeOffset dayStart)
        {
            for (var i = 0; i < trip.StopTimes.Count; i++)
            {
                var stopTime = trip.StopTimes[i];
                _usedStops.Add(stopTime.StopAtcoCode);
                if (!stopTime.CanBoard || !feed.ScopeStops.Contains(stopTime.StopAtcoCode))
                {
                    continue;
                }

                if (!_schedule.TryGetValue(stopTime.StopAtcoCode, out var list))
                {
                    _schedule[stopTime.StopAtcoCode] = list = [];
                }

                list.Add(new ScheduledDeparture(trip, i, dayStart.AddSeconds(stopTime.DepartureSeconds)));
            }
        }

        /// <summary>Every stop a loaded trip calls at (or in scope) that the feed gives a position for.</summary>
        public Dictionary<string, Stop> UsedStopsWithDetails()
        {
            var stops = new Dictionary<string, Stop>(_usedStops.Count, StringComparer.Ordinal);
            foreach (var id in _usedStops)
            {
                if (feed.Stops.TryGetValue(id, out var stop))
                {
                    stops[id] = stop;
                }
            }

            return stops;
        }

        public Dictionary<string, ScheduledDeparture[]> SortedSchedule()
        {
            var byStop = new Dictionary<string, ScheduledDeparture[]>(_schedule.Count, StringComparer.Ordinal);
            foreach (var (stop, list) in _schedule)
            {
                var array = list.ToArray();
                // Board order, so output is stable across loads.
                Array.Sort(array, static (x, y) => BoardOrder.Compare(x.At, x.Trip.TripId, y.At, y.Trip.TripId));
                byStop[stop] = array;
            }

            return byStop;
        }
    }
}
