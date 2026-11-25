using BusDepartureBoard.Domain;
using BusDepartureBoard.Engine.Prediction;
using BusDepartureBoard.Engine.Tracking;

namespace BusDepartureBoard.Engine;

/// <summary>What one tick produced: the new snapshot, the stop passages to persist and the match counters.</summary>
public sealed record TickResult(DepartureSnapshot Snapshot, IReadOnlyList<StopPassage> Passages, MatchStats Stats);

/// <summary>
/// What the tracker decided for one accepted ping on a matched track. For observers such as the track audit; the engine
/// itself does not need it.
/// </summary>
public sealed record TrackStep(VehicleId Vehicle, VehiclePing Ping, TripRef Trip, Pattern Pattern, ProgressStep Step);

/// <summary>
/// Owns all mutable state. Single consumer: callers must invoke <see cref="Apply"/> from one thread at a time, so the
/// hot path needs no locks. No I/O and no clock reads: time arrives as an argument.
/// </summary>
public sealed partial class Engine(
    Network network,
    ITripMatcher matcher,
    IEtaPredictor predictor,
    TrackingOptions? trackingOptions = null,
    TimeZoneInfo? zone = null,
    PredictionOptions? predictionOptions = null)
{
    private readonly TrackingOptions _options = trackingOptions ?? new TrackingOptions();
    private readonly PredictionOptions _prediction = predictionOptions ?? new PredictionOptions();
    private readonly TimeZoneInfo _zone = zone ?? TimeZoneInfo.FindSystemTimeZoneById("Europe/London");
    private readonly Dictionary<VehicleId, VehicleTrack> _tracks = [];
    private readonly Dictionary<TripRef, VehicleId> _holders = [];

    // The furthest distance a vehicle really advanced on a trip before letting go of it (the current holder's progress is
    // read from its track). Stops behind it stay off the trip's board, even after its bus is lost or another vehicle takes
    // the trip over. A track let go of for running off the route keeps nothing: it is likelier a wrong match than a bus
    // that passed those stops.
    private readonly Dictionary<TripRef, (string PatternId, double Distance)> _furthest = [];

    // The next trips inferred last tick, so the tick that ends one can say how it ended.
    private Dictionary<VehicleId, Inference> _inferences = [];
    private long _generation;

    private sealed record Inference(TripRef From, TripRef Next);

    public Network Network { get; private set; } = network;

    /// <summary>Tracks held right now, lost ones included until they are evicted.</summary>
    public int TrackCount => _tracks.Count;

    /// <summary>Called for every ping the tracker decided on (seed or advance), after the track was updated.</summary>
    public Action<TrackStep>? StepObserver { get; set; }

    /// <summary>Swap in a new network (target: versioned atomic swap). Tracks are re-matched on their next ping.</summary>
    public void SetNetwork(Network network)
    {
        Network = network;
        _holders.Clear();
        _furthest.Clear();
        _inferences.Clear();
        foreach (var track in _tracks.Values)
        {
            Release(track, keepProgress: false); // the old network's trips
            track.TerminusArrival = null;
            track.State = TrackState.Unmatched;
        }
    }

    public TickResult Apply(PingBatch batch, DateTimeOffset now)
    {
        var passages = new List<StopPassage>();
        var stats = new MatchStats();

        Ingest(batch, now, passages, stats);
        AgeTracks(now);

        // 5. Predict every matched trip, 6. build the boards.
        var live = PredictLiveTrips(now, stats);
        var inferred = InferNextTrips(now, live.Trips, stats);
        var (departures, liveTrips) = BuildBoards(now, live, inferred, stats);
        var vehicles = BuildViews(stats, live.Delays);

        var snapshot = new DepartureSnapshot(
            ++_generation,
            now,
            // Lag of the data itself: when we fetched minus the newest position it contains.
            FeedLag: batch.Pings.Count == 0 ? null : batch.FetchedAt - batch.Pings.Max(p => p.RecordedAt),
            DeparturesByStop: departures,
            Vehicles: vehicles,
            LiveTrips: liveTrips);

        return new TickResult(snapshot, passages, stats);
    }

    // 1. Ingest: one vehicle at a time, oldest ping first.
    private void Ingest(PingBatch batch, DateTimeOffset now, List<StopPassage> passages, MatchStats stats)
    {
        foreach (var group in batch.Pings.GroupBy(p => p.Vehicle))
        {
            _tracks.TryGetValue(group.Key, out var track);
            foreach (var ping in group.OrderBy(p => p.RecordedAt))
            {
                var op = stats.For(ping.Vehicle.Operator);

                // 80% of rows repeat a ping already seen: vehicles report about every 29 s and we poll every 15 s.
                if (track?.LastPing is { } last && ping.RecordedAt <= last.RecordedAt)
                {
                    op.RepeatsDropped++;
                    continue;
                }

                if (ping.RecordedAt > now + _options.FutureTolerance)
                {
                    op.FutureDropped++;
                    continue;
                }

                // About 70% of the vehicles a poll lists are hours old. They never create or advance a track.
                if (ping.RecordedAt < now - _options.DropOnArrivalOlderThan)
                {
                    op.StaleOnArrivalDropped++;
                    continue;
                }

                op.FreshPings++;
                if (track is null)
                {
                    _tracks[group.Key] = track = new VehicleTrack { Vehicle = group.Key };
                }

                Process(track, ping, op, passages);
            }
        }
    }

    // 2. Match and project, 3. passages.
    private void Process(VehicleTrack track, VehiclePing ping, OperatorStats op, List<StopPassage> passages)
    {
        track.LastPing = ping;
        if (track.TerminusArrival is { } waiting && !NearTerminus(waiting, ping))
        {
            track.TerminusArrival = null; // it drove off
        }

        if (track.State == TrackState.Stale)
        {
            // A ping on a stale track resumes it on the same trip.
            track.State = track.Trip is null ? TrackState.Unmatched : TrackState.Matched;
        }

        var key = MatchKey.From(ping);
        if (track.Trip is not null && key is { } k && (track.MatchedKey is not { } held || !k.SameTrip(held)))
        {
            // A new key is the next trip in the vehicle's block. (Block chaining is target work.)
            Release(track);
            track.State = TrackState.Unmatched;
        }

        if (track.Trip is null)
        {
            TryMatch(track, ping, key, op);
            return;
        }

        Advance(track, ping, op, passages);
    }

    private void TryMatch(VehicleTrack track, VehiclePing ping, MatchKey? key, OperatorStats op)
    {
        var result = matcher.Match(ping, Network, track);
        var outcome = result.Outcome;

        if (result.Trip is { } tripRef)
        {
            if (!Network.Trips.TryGetValue(tripRef, out var trip) || !Network.Patterns.TryGetValue(trip.PatternId, out var pattern))
            {
                outcome = MatchOutcome.NoTrip;
            }
            else if (IsTakenByAnother(tripRef, track.Vehicle))
            {
                // The first holder keeps the trip; swapping on every ping would make the board flap.
                outcome = MatchOutcome.TripTaken;
            }
            else
            {
                // Back on the trip it let go of: it cannot be behind where it got to, so the seed starts there and the
                // stops it already passed are not passed again.
                var resumed = track.Released is { } r && r.Trip == tripRef && r.PatternId == pattern.Id ? r : null;
                var step = ProgressTracker.Seed(trip, pattern, ping, _zone, _options, resumed?.DistanceAlongPattern ?? 0);
                if (resumed is { OffRoute: true } && step.OffsetMeters > _options.OffRouteMeters)
                {
                    // Dropped for running off the pattern and still off it (a diversion): matching now would only drop it
                    // again five pings later. It may match once it is back on the route.
                    outcome = MatchOutcome.OffPattern;
                }
                else
                {
                    Claim(track, tripRef, pattern, key);
                    track.DistanceAlongPattern = step.DistanceAlongMeters;
                    track.AdvancedMeters = resumed?.DistanceAlongPattern ?? 0;
                    track.LastProjectedAt = ping.RecordedAt;
                    track.ConsecutiveOffRoute = step.OffsetMeters > _options.OffRouteMeters ? 1 : 0;
                    NoteTerminus(track, pattern, ping, before: null);
                    StepObserver?.Invoke(new TrackStep(track.Vehicle, ping, tripRef, pattern, step));
                    // The stops before the seed were not observed, so there are no passages here.
                }
            }
        }

        op.CountOutcome(outcome);
        if (track.Trip is null && track.State == TrackState.Lost)
        {
            track.State = TrackState.Unmatched;
        }
    }

    private void Advance(VehicleTrack track, VehiclePing ping, OperatorStats op, List<StopPassage> passages)
    {
        var tripRef = track.Trip!.Value;
        if (!Network.Trips.TryGetValue(tripRef, out var trip) || !Network.Patterns.TryGetValue(trip.PatternId, out var pattern))
        {
            Release(track);
            track.State = TrackState.Unmatched;
            return;
        }

        var before = track.DistanceAlongPattern;
        var since = track.LastProjectedAt ?? ping.RecordedAt;
        var step = ProgressTracker.Advance(before, (ping.RecordedAt - since).TotalSeconds, ping, pattern, _options);
        var atEnd = before >= pattern.StopDistances[^1] - _options.EndOfTripMeters;
        StepObserver?.Invoke(new TrackStep(track.Vehicle, ping, tripRef, pattern, step));

        switch (step.Kind)
        {
            case ProgressKind.Advanced:
                EmitPassages(track, trip, pattern, ping, before, step.DistanceAlongMeters, op, passages);
                track.DistanceAlongPattern = step.DistanceAlongMeters;
                track.AdvancedMeters = step.DistanceAlongMeters;
                track.LastProjectedAt = ping.RecordedAt;
                track.ConsecutiveOffRoute = 0;
                NoteTerminus(track, pattern, ping, before);
                break;

            case ProgressKind.Held:
                track.LastProjectedAt = ping.RecordedAt;
                track.ConsecutiveOffRoute = 0;
                break;

            case ProgressKind.BackwardIgnored:
                op.BackwardJumps++;
                CountOffRoute(track, op, atEnd, countAsOffRoutePing: false);
                break;

            case ProgressKind.OffRoute:
                CountOffRoute(track, op, atEnd, countAsOffRoutePing: true);
                break;
        }
    }

    /// <summary>
    /// A ping the track cannot use. At the end of the trip the bus is free to drive off to the depot, so nothing counts;
    /// otherwise enough in a row drops the trip and the next ping re-matches from scratch.
    /// </summary>
    private void CountOffRoute(VehicleTrack track, OperatorStats op, bool atEnd, bool countAsOffRoutePing)
    {
        if (atEnd)
        {
            return;
        }

        if (countAsOffRoutePing)
        {
            op.OffRoutePings++;
        }

        if (++track.ConsecutiveOffRoute >= _options.OffRoutePingsToUnmatch)
        {
            op.Unmatches++;
            Release(track, keepProgress: false);
            track.Released = track.Released is { } released ? released with { OffRoute = true } : null;
            track.State = TrackState.OffRoute;
        }
    }

    private void EmitPassages(
        VehicleTrack track, Trip trip, Pattern pattern, VehiclePing ping,
        double from, double to, OperatorStats op, List<StopPassage> passages)
    {
        var crossed = ProgressTracker.StopsCrossed(pattern, from, to);
        var (offset, length) = crossed.GetOffsetAndLength(pattern.StopDistances.Count);
        if (length == 0 || track.LastProjectedAt is not { } startedAt)
        {
            return;
        }

        var elapsed = ping.RecordedAt - startedAt;
        for (var i = offset; i < offset + length; i++)
        {
            var stopDistance = pattern.StopDistances[i];
            var share = to > from ? (stopDistance - from) / (to - from) : 1;
            var observed = Math.Abs(stopDistance - from) <= _options.PassageObservedMeters
                || Math.Abs(stopDistance - to) <= _options.PassageObservedMeters;
            passages.Add(new StopPassage(
                new TripRef(trip.TripId, trip.ServiceDate),
                track.Vehicle,
                pattern.StopAtcoCodes[i],
                startedAt + elapsed * share,
                Interpolated: !observed,
                StopIndex: i));
            op.Passages++;
        }
    }

    // 4. Stale and lost.
    private void AgeTracks(DateTimeOffset now)
    {
        List<VehicleId>? evict = null;
        foreach (var track in _tracks.Values)
        {
            var age = now - track.LastPing!.RecordedAt;
            if (age > _options.LostAfter)
            {
                if (track.State != TrackState.Lost)
                {
                    Release(track);
                    track.State = TrackState.Lost;
                }

                if (age > _options.LostEviction)
                {
                    (evict ??= []).Add(track.Vehicle);
                }
            }
            else if (age > _options.StaleAfter && track.State != TrackState.Stale)
            {
                track.State = TrackState.Stale;
            }
        }

        if (evict is not null)
        {
            foreach (var vehicle in evict)
            {
                _tracks.Remove(vehicle);
            }
        }
    }

    // Snapshot: one view per track that is not lost. Also the vehicle counts the match rate is made of.
    private List<VehicleView> BuildViews(MatchStats stats, Dictionary<VehicleId, double> delays)
    {
        var views = new List<VehicleView>(_tracks.Count);
        foreach (var track in _tracks.Values)
        {
            if (track.State == TrackState.Lost)
            {
                continue;
            }

            var ping = track.LastPing!;
            views.Add(new VehicleView(
                track.Vehicle, ping.Lat, ping.Lon, ping.Bearing, ping.Line, track.State,
                track.Trip?.TripId, track.Trip is null ? null : track.DistanceAlongPattern,
                delays.TryGetValue(track.Vehicle, out var delay) ? delay : null));

            var op = stats.For(track.Vehicle.Operator);
            op.Vehicles++;
            if (track.State == TrackState.Stale)
            {
                continue;
            }

            op.FreshVehicles++;
            if (track.MatchedKey is not null || MatchKey.From(ping) is not null)
            {
                op.KeyedVehicles++;
            }

            if (track.State == TrackState.Matched)
            {
                op.MatchedVehicles++;
            }
        }

        return views;
    }

    private bool IsTakenByAnother(TripRef trip, VehicleId self) =>
        _holders.TryGetValue(trip, out var holder)
        && holder != self
        && _tracks.TryGetValue(holder, out var other)
        && other.State == TrackState.Matched;

    private void Claim(VehicleTrack track, TripRef tripRef, Pattern pattern, MatchKey? key)
    {
        // A stale holder does not block a vehicle that is actually running the trip.
        if (_holders.TryGetValue(tripRef, out var holder) && holder != track.Vehicle && _tracks.TryGetValue(holder, out var stale))
        {
            Release(stale);
            stale.State = TrackState.Unmatched;
        }

        _holders[tripRef] = track.Vehicle;
        track.Trip = tripRef;
        track.PatternId = pattern.Id;
        track.MatchedKey = key;
        track.State = TrackState.Matched;
        track.Released = null;
    }

    /// <summary>
    /// Lets go of the trip and everything tracked along it, remembering how far it got (see <see cref="VehicleTrack.Released"/>).
    /// With <paramref name="keepProgress"/> the stops it really passed stay off the trip's board. The caller sets the state
    /// that follows.
    /// </summary>
    private void Release(VehicleTrack track, bool keepProgress = true)
    {
        if (keepProgress)
        {
            KeepFurthest(track);
        }

        if (track.Trip is { } trip)
        {
            if (_holders.TryGetValue(trip, out var holder) && holder == track.Vehicle)
            {
                _holders.Remove(trip);
            }

            if (track.PatternId is { } patternId)
            {
                // The floor is what the trip really advanced to: a seed was only a guess and must not hold a match back.
                track.Released = new ReleasedTrip(trip, patternId, track.AdvancedMeters, OffRoute: false);
            }
        }

        track.Trip = null;
        track.PatternId = null;
        track.MatchedKey = null;
        track.DistanceAlongPattern = 0;
        track.AdvancedMeters = 0;
        track.DelayImplausible = false;
        track.LastProjectedAt = null;
        track.ConsecutiveOffRoute = 0;
    }
}
