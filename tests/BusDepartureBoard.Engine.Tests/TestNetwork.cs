using BusDepartureBoard.Domain;

namespace BusDepartureBoard.Engine.Tests;

/// <summary>
/// Small hand-built networks on a flat patch of ground at 54°N, 1°W. Positions are given in metres east and north of that
/// origin, so a test reads as "500 m along a straight road". Times are UTC (the tests run the engine in UTC).
/// </summary>
internal static class TestNetwork
{
    public static readonly DateOnly Date = new(2026, 11, 25);
    public static readonly DateTimeOffset Eight = new(2026, 11, 25, 8, 0, 0, TimeSpan.Zero);

    private const double OriginLat = 54.0;
    private const double OriginLon = -1.0;
    private const double MetersPerDegree = 6_371_008.8 * Math.PI / 180.0;

    /// <summary>Metres per second of the timetable: 1000 m take a minute.</summary>
    private const double MetersPerSecond = 1000.0 / 60.0;

    public static (double Lat, double Lon) At(double east, double north = 0) =>
        (OriginLat + north / MetersPerDegree,
            OriginLon + east / (MetersPerDegree * Math.Cos((OriginLat + north / MetersPerDegree) * Math.PI / 180.0)));

    /// <summary>A straight road east, vertices and stops every kilometre: S0 at 0 m to S3 at 3000 m.</summary>
    public static readonly (double East, double North)[] Straight = [(0, 0), (1000, 0), (2000, 0), (3000, 0)];

    /// <summary>A square loop that starts and ends at the same corner: 4000 m, with S1 at the far corner (2000 m).</summary>
    public static readonly (double East, double North)[] Loop = [(0, 0), (1000, 0), (1000, 1000), (0, 1000), (0, 0)];

    public static Pattern MakePattern(string id, (double East, double North)[] polyline, params int[] stopVertices)
    {
        var line = polyline.Select(p => At(p.East, p.North)).ToArray();
        var stops = stopVertices.Select(i => line[i]).ToArray();
        var cumulative = Polylines.CumulativeMeters(line);
        return new Pattern(
            id,
            stopVertices.Select((_, i) => "S" + i).ToArray(),
            line,
            Polylines.StopDistances(line, cumulative, stops),
            cumulative);
    }

    /// <summary>The same, with the stops named by <paramref name="codes"/> instead of S0, S1, ...</summary>
    public static Pattern MakePattern(string id, (double East, double North)[] polyline, string[] codes, int[] stopVertices) =>
        MakePattern(id, polyline, stopVertices) with { StopAtcoCodes = codes };

    public static Trip MakeTrip(
        string id, Pattern pattern, int departSeconds, TravelDirection? direction = TravelDirection.Outbound,
        string op = "OP", string line = "1")
    {
        var times = pattern.StopDistances
            .Select((d, i) =>
            {
                var at = departSeconds + (int)Math.Round(d / MetersPerSecond);
                return new TripStopTime(pattern.StopAtcoCodes[i], at, at, IsTimepoint: true);
            })
            .ToArray();
        // The last stop is where a trip ends: nobody boards there.
        times[^1] = times[^1] with { CanBoard = false };
        return new Trip(id, op, line, direction, "Terminus", null, null, pattern.Id, Date, times);
    }

    /// <summary>A network of the given patterns and trips, with both matcher indexes built the way the loader builds them.</summary>
    public static Network Build(
        IEnumerable<Pattern> patterns, IEnumerable<Trip> trips, bool withOriginIndex = true,
        IReadOnlyDictionary<TripRef, TripRef>? nextInBlock = null)
    {
        var patternMap = patterns.ToDictionary(p => p.Id);
        var tripMap = new Dictionary<TripRef, Trip>();
        var origins = new Dictionary<OriginKey, List<TripRef>>();
        var lines = new Dictionary<LineDepartureKey, List<TripRef>>();
        var stops = new Dictionary<string, Stop>();
        var midnight = new DateTimeOffset(Date.Year, Date.Month, Date.Day, 0, 0, 0, TimeSpan.Zero);
        var schedule = new Dictionary<string, List<ScheduledDeparture>>();

        foreach (var trip in trips)
        {
            var tripRef = new TripRef(trip.TripId, trip.ServiceDate);
            tripMap[tripRef] = trip;
            var pattern = patternMap[trip.PatternId];
            for (var i = 0; i < trip.StopTimes.Count; i++)
            {
                var point = Polylines.PointAt(pattern.Polyline, pattern.Cumulative, pattern.StopDistances[i]);
                stops[trip.StopTimes[i].StopAtcoCode] = new Stop(trip.StopTimes[i].StopAtcoCode, "Stop", point.Lat, point.Lon);
            }

            for (var i = 0; i < trip.StopTimes.Count; i++)
            {
                if (!trip.StopTimes[i].CanBoard)
                {
                    continue;
                }

                if (!schedule.TryGetValue(trip.StopTimes[i].StopAtcoCode, out var at))
                {
                    schedule[trip.StopTimes[i].StopAtcoCode] = at = [];
                }

                at.Add(new ScheduledDeparture(trip, i, midnight.AddSeconds(trip.StopTimes[i].DepartureSeconds)));
            }

            var departure = midnight.AddSeconds(trip.StopTimes[0].DepartureSeconds);
            AddTo(origins, new OriginKey(trip.Operator, trip.Line, trip.StopTimes[0].StopAtcoCode, departure), tripRef);
            AddTo(lines, new LineDepartureKey(trip.Operator, trip.Line, departure), tripRef);
        }

        return new Network
        {
            Version = "test",
            ServiceDate = Date,
            Stops = stops,
            ScopeStops = stops.Keys.ToHashSet(),
            ScheduleByStop = schedule.ToDictionary(
                kv => kv.Key,
                kv => kv.Value.OrderBy(d => d.At).ThenBy(d => d.Trip.TripId, StringComparer.Ordinal).ToArray()),
            NextInBlock = nextInBlock ?? new Dictionary<TripRef, TripRef>(),
            Patterns = patternMap,
            Trips = tripMap,
            TripsByOrigin = withOriginIndex
                ? origins.ToDictionary(kv => kv.Key, kv => (IReadOnlyList<TripRef>)kv.Value)
                : new Dictionary<OriginKey, IReadOnlyList<TripRef>>(),
            TripsByLineDeparture = lines.ToDictionary(kv => kv.Key, kv => (IReadOnlyList<TripRef>)kv.Value),
        };
    }

    /// <summary>One outbound trip on the straight road, leaving S0 at 08:00.</summary>
    public static Network StraightWithOneTrip(out Trip trip)
    {
        var pattern = MakePattern("p1", Straight, 0, 1, 2, 3);
        trip = MakeTrip("t1", pattern, 8 * 3600);
        return Build([pattern], [trip]);
    }

    public static TripRef Ref(string tripId) => new(tripId, Date);

    /// <summary>
    /// A ping at (east, north) metres. By default it carries the key of the 08:00 trip leaving S0 on line 1, outbound,
    /// and a bearing due east.
    /// </summary>
    public static VehiclePing Ping(
        DateTimeOffset at, double east, double north = 0, string vehicle = "V1", string op = "OP",
        double? bearing = 90, string? line = "1", string? published = null, TravelDirection? direction = TravelDirection.Outbound,
        string? origin = "S0", DateTimeOffset? aimed = null, bool keyed = true)
    {
        var (lat, lon) = At(east, north);
        return new VehiclePing(
            new VehicleId(op, vehicle), at, lat, lon, bearing, line, published, direction, origin,
            keyed ? aimed ?? Eight : null, null, null);
    }

    private static void AddTo<TKey>(Dictionary<TKey, List<TripRef>> map, TKey key, TripRef tripRef)
        where TKey : notnull
    {
        if (!map.TryGetValue(key, out var list))
        {
            map[key] = list = [];
        }

        list.Add(tripRef);
    }
}
