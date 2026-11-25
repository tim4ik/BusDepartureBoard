using BusDepartureBoard.Domain;

namespace BusDepartureBoard.Engine.Tracking;

/// <summary>
/// MVP matching strategy: (operator, line or published line name, origin stop, origin aimed departure ±1 min) looked up in
/// <see cref="Network.TripsByOrigin"/>, or in <see cref="Network.TripsByLineDeparture"/> when the origin is missing from
/// GTFS. Several candidates are narrowed by direction and by distance to the pattern; whatever is left must be exactly
/// one trip, within <see cref="TrackingOptions.MatchPatternMeters"/> of the ping. Pure: it knows nothing of other vehicles.
/// </summary>
public sealed class LineOriginTimeMatcher(TrackingOptions? options = null) : ITripMatcher
{
    private readonly TrackingOptions _options = options ?? new TrackingOptions();

    public MatchResult Match(VehiclePing ping, Network net, VehicleTrack? prior)
    {
        if (MatchKey.From(ping) is not { } key)
        {
            return new MatchResult(null, MatchOutcome.NoKey);
        }

        // A bus keeps its key for the whole trip, so after the first ping matching costs nothing.
        if (prior is { Trip: { } held, MatchedKey: { } heldKey } && heldKey.SameTrip(key) && net.Trips.ContainsKey(held))
        {
            return new MatchResult(held, MatchOutcome.Matched);
        }

        var originKnown = key.OriginStop is { } origin && net.Stops.ContainsKey(origin);
        var candidates = originKnown ? ByOrigin(ping, key, net) : ByLineAndTime(ping, key, net);
        var found = originKnown ? MatchOutcome.Matched : MatchOutcome.MatchedByLineTime;
        if (candidates.Count == 0)
        {
            return new MatchResult(null, MatchOutcome.NoTrip);
        }

        if (candidates.Count > 1 && TravelDirections.FromSiri(ping.Direction) is { } direction)
        {
            var sameWay = candidates.Where(c => net.Trips[c].Direction == direction).ToList();
            if (sameWay.Count > 0)
            {
                candidates = sameWay;
            }
        }

        // The sanity check on every new match: the ping must lie on the trip's pattern, which guards against a wrong key
        // such as a bus still broadcasting its previous trip.
        var onPattern = candidates.Where(c => IsNearPattern(ping, net, c)).ToList();
        return onPattern.Count switch
        {
            0 => new MatchResult(null, MatchOutcome.OffPattern),
            1 => new MatchResult(onPattern[0], found),
            _ => new MatchResult(null, MatchOutcome.Ambiguous),
        };
    }

    private List<TripRef> ByOrigin(VehiclePing ping, MatchKey key, Network net) =>
        Lookup(ping, key.AimedDeparture, (line, at) =>
            net.TripsByOrigin.GetValueOrDefault(new OriginKey(ping.Vehicle.Operator, line, key.OriginStop!, at)));

    private List<TripRef> ByLineAndTime(VehiclePing ping, MatchKey key, Network net) =>
        Lookup(ping, key.AimedDeparture, (line, at) =>
            net.TripsByLineDeparture.GetValueOrDefault(new LineDepartureKey(ping.Vehicle.Operator, line, at)));

    /// <summary>
    /// The departure nearest the aimed one within the tolerance: the exact instant first, then a second further out
    /// either side at a time. Timetable instants are whole seconds, so stepping by seconds misses none, and the indexes
    /// stay plain dictionaries. Only an unmatched vehicle gets here, and most hit at the first step. <c>Line</c> is
    /// tried before the published name.
    /// </summary>
    private List<TripRef> Lookup(
        VehiclePing ping, DateTimeOffset aimed, Func<string, DateTimeOffset, IReadOnlyList<TripRef>?> find)
    {
        var lines = new List<string>(2) { ping.Line! };
        if (ping.PublishedLineName is { Length: > 0 } published && published != ping.Line)
        {
            lines.Add(published);
        }

        var whole = aimed.AddTicks(-(aimed.Ticks % TimeSpan.TicksPerSecond));
        var steps = (int)_options.MatchTimeTolerance.TotalSeconds;
        var hits = new List<TripRef>();
        for (var step = 0; step <= steps; step++)
        {
            foreach (var line in lines)
            {
                Collect(find(line, whole.AddSeconds(step)), hits);
                if (step > 0)
                {
                    Collect(find(line, whole.AddSeconds(-step)), hits);
                }

                if (hits.Count > 0)
                {
                    return hits.Distinct().ToList(); // a published name only matters when the line itself found nothing
                }
            }
        }

        return [];
    }

    private static void Collect(IReadOnlyList<TripRef>? refs, List<TripRef> into)
    {
        if (refs is not null)
        {
            into.AddRange(refs);
        }
    }

    private bool IsNearPattern(VehiclePing ping, Network net, TripRef tripRef)
    {
        if (!net.Trips.TryGetValue(tripRef, out var trip) || !net.Patterns.TryGetValue(trip.PatternId, out var pattern))
        {
            return false;
        }

        var projection = Polylines.Project(pattern.Polyline, pattern.Cumulative, ping.Lat, ping.Lon);
        return projection.OffsetMeters <= _options.MatchPatternMeters;
    }
}
