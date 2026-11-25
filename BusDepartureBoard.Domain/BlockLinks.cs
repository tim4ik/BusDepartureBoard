namespace BusDepartureBoard.Domain;

/// <summary>
/// Thresholds for linking a trip to the next one its bus runs. Defaults are the starting values; <c>block-audit</c>
/// measures how the links hold up, so they bind from <c>BusEta:BlockLinks</c>.
/// </summary>
public sealed record BlockLinkOptions
{
    public const string Section = "BusEta:BlockLinks";

    /// <summary>The next trip must start within this of the previous trip's last stop: the bus has to get there.</summary>
    public double MaxTerminusMeters { get; init; } = 200;

    /// <summary>A block's next trip must leave within this of the previous trip's scheduled arrival.</summary>
    public TimeSpan MaxBlockGap { get; init; } = TimeSpan.FromMinutes(60);

    /// <summary>
    /// A guessed next trip (no block in the feed) must leave within this of the previous trip's scheduled arrival. Tighter
    /// than <see cref="MaxBlockGap"/>: with nothing but the line to go on, a long wait is more likely another bus.
    /// </summary>
    public TimeSpan MaxGuessGap { get; init; } = TimeSpan.FromMinutes(30);
}

/// <summary>
/// Which trip a bus runs after the one it finishes: the basis of next-trip inference at a terminus. Pure: a function of the
/// trips, the stops and the options.
/// </summary>
public static class BlockLinks
{
    /// <summary>
    /// Links each trip to the next one of its block (same operator and block id, across service dates so a block that runs
    /// past midnight reaches the next day's trips), in order of departure. A link is kept only when the next trip starts
    /// near where the previous one ends and soon after it arrives. Trips with no block are paired by <see cref="Guess"/>.
    /// </summary>
    public static Dictionary<TripRef, TripRef> Build(
        IEnumerable<Trip> trips, IReadOnlyDictionary<string, Stop> stops, TimeZoneInfo zone, BlockLinkOptions options)
    {
        var all = trips.Where(t => t.StopTimes.Count > 1).ToList();
        var times = new TripTimes(zone);
        var links = new Dictionary<TripRef, TripRef>();
        var blocks = all.Where(t => !string.IsNullOrEmpty(t.BlockId)).GroupBy(t => (t.Operator, t.BlockId));
        foreach (var block in blocks)
        {
            var ordered = block
                .Select(t => (Trip: t, Departs: times.Departs(t)))
                .OrderBy(x => x.Departs)
                .ThenBy(x => x.Trip.TripId, StringComparer.Ordinal)
                .ToList();
            for (var i = 0; i + 1 < ordered.Count; i++)
            {
                var (previous, _) = ordered[i];
                var (next, nextDeparts) = ordered[i + 1];
                var gap = nextDeparts - times.Arrives(previous);
                if (gap >= TimeSpan.Zero && gap <= options.MaxBlockGap && StartsNearEnd(previous, next, stops, options))
                {
                    links[previous.Ref] = next.Ref;
                }
            }
        }

        Guess(all.Where(t => string.IsNullOrEmpty(t.BlockId)), stops, times, options, links);
        return links;
    }

    /// <summary>
    /// For trips with no block id: a trip that ends at a terminus is assumed to be followed by the earliest trip of the same
    /// operator and line that leaves near that terminus soon after it arrives, which is the return working. Each trip is
    /// claimed by one predecessor, in order of arrival, so buses finishing one after another queue for the departures instead
    /// of all pointing at the first. A guess is weaker than a block: <c>block-audit</c> measures it per operator and
    /// <c>InferNextTripOperators</c> switches it off where it fails.
    /// </summary>
    private static void Guess(
        IEnumerable<Trip> unblocked, IReadOnlyDictionary<string, Stop> stops, TripTimes times, BlockLinkOptions options,
        Dictionary<TripRef, TripRef> links)
    {
        foreach (var group in unblocked.GroupBy(t => (t.Operator, t.Line)))
        {
            var departing = group
                .Select(t => (Trip: t, Departs: times.Departs(t)))
                .OrderBy(x => x.Departs).ThenBy(x => x.Trip.TripId, StringComparer.Ordinal).ToList();
            var arriving = group
                .Select(t => (Trip: t, Arrives: times.Arrives(t)))
                .OrderBy(x => x.Arrives).ThenBy(x => x.Trip.TripId, StringComparer.Ordinal).ToList();
            var claimed = new HashSet<TripRef>();
            var from = 0;
            foreach (var (previous, arrives) in arriving)
            {
                // Arrivals only increase, so a departure before this arrival never qualifies for a later one either.
                while (from < departing.Count && departing[from].Departs < arrives)
                {
                    from++;
                }

                for (var i = from; i < departing.Count && departing[i].Departs - arrives <= options.MaxGuessGap; i++)
                {
                    var next = departing[i].Trip;
                    if (claimed.Contains(next.Ref) || next == previous || !StartsNearEnd(previous, next, stops, options))
                    {
                        continue;
                    }

                    claimed.Add(next.Ref);
                    links[previous.Ref] = next.Ref;
                    break;
                }
            }
        }
    }

    private static bool StartsNearEnd(
        Trip previous, Trip next, IReadOnlyDictionary<string, Stop> stops, BlockLinkOptions options) =>
        stops.TryGetValue(previous.StopTimes[^1].StopAtcoCode, out var end)
        && stops.TryGetValue(next.StopTimes[0].StopAtcoCode, out var start)
        && Polylines.DistanceMeters(end.Lat, end.Lon, start.Lat, start.Lon) <= options.MaxTerminusMeters;

    /// <summary>First departures and last arrivals as instants, with each service day's start converted once.</summary>
    private sealed class TripTimes(TimeZoneInfo zone)
    {
        private readonly Dictionary<DateOnly, DateTimeOffset> _dayStarts = [];

        public DateTimeOffset Departs(Trip trip) => DayStart(trip.ServiceDate).AddSeconds(trip.StopTimes[0].DepartureSeconds);

        public DateTimeOffset Arrives(Trip trip) => DayStart(trip.ServiceDate).AddSeconds(trip.StopTimes[^1].ArrivalSeconds);

        private DateTimeOffset DayStart(DateOnly date) =>
            _dayStarts.TryGetValue(date, out var start) ? start : _dayStarts[date] = ServiceTime.StartOfDay(date, zone);
    }
}
