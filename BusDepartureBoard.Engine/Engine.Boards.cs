using BusDepartureBoard.Domain;
using BusDepartureBoard.Engine.Prediction;
using BusDepartureBoard.Engine.Tracking;

namespace BusDepartureBoard.Engine;

// Tick steps 5-6: predict every matched trip, infer the next trip of a bus waiting at a terminus, and merge both with the
// timetable into a board per stop. Also the terminus bookkeeping the inference rests on.
public sealed partial class Engine
{
    /// <summary>What step 5 found: the ETAs of live trips by stop, the trips they belong to and each vehicle's delay.</summary>
    private sealed record LiveTrips(
        Dictionary<string, List<StopEta>> ByStop, HashSet<TripRef> Trips, Dictionary<VehicleId, double> Delays);

    /// <summary>Next trips inferred this tick: their ETAs by stop, and the trips.</summary>
    private sealed record InferredTrips(Dictionary<string, List<StopEta>> ByStop, HashSet<TripRef> Trips);

    // --- Step 5: live trips ---------------------------------------------------------------------------------------

    /// <summary>
    /// One <see cref="TripProgress"/> and one predictor call for every track that is matched and fresh. Stale, lost, unmatched
    /// and off-route tracks drive nothing: a vehicle leaves the live column the moment it goes stale.
    /// </summary>
    private LiveTrips PredictLiveTrips(DateTimeOffset now, MatchStats stats)
    {
        var live = new LiveTrips([], [], []);
        foreach (var track in _tracks.Values)
        {
            if (track.State != TrackState.Matched || track.Trip is not { } tripRef || track.LastPing is not { } ping
                || !Network.Trips.TryGetValue(tripRef, out var trip) || !Network.Patterns.TryGetValue(trip.PatternId, out var pattern))
            {
                continue;
            }

            var op = stats.For(track.Vehicle.Operator);
            var observed = track.LastProjectedAt ?? ping.RecordedAt;
            var scheduled = Schedule.TimeAt(trip, pattern, track.DistanceAlongPattern, observed, _zone, _prediction.PassedStopMeters);
            var delay = (observed - scheduled).TotalSeconds;
            if (delay < 0 && IsWaitingToStart(trip, pattern, track.DistanceAlongPattern, observed))
            {
                // On its stand before its departure: it waits for its time, so it is on time, not early (and not a wrong
                // match for being more than MaxEarlyDelay early).
                delay = 0;
            }

            live.Delays[track.Vehicle] = delay;

            var progress = new TripProgress(
                trip, track.DistanceAlongPattern, observed, delay,
                SecondsSinceLastPing: Math.Max(0, (int)(now - ping.RecordedAt).TotalSeconds),
                ReadyAt: ReadyAt(track, tripRef, trip));
            var etas = predictor.Predict(progress, Network, now);
            track.DelayImplausible = etas.Count == 0 && !ScheduleDelayPredictor.IsBelievable(delay, _prediction);
            if (track.DelayImplausible)
            {
                // Far more likely a wrong match than a real bus: the trip shows schedule-only.
                op.ImplausibleDelays++;
                continue;
            }

            op.LiveTrips++;
            live.Trips.Add(tripRef);
            AddByStop(live.ByStop, etas);
        }

        return live;
    }

    /// <summary>
    /// Whether the bus is still at its origin before the trip's departure: within <see cref="PredictionOptions.AtTerminusMeters"/>
    /// of the first stop along the route (a stand can lie a little beyond the stop) and observed before the departure time.
    /// </summary>
    private bool IsWaitingToStart(Trip trip, Pattern pattern, double distance, DateTimeOffset observed) =>
        trip.StopTimes.Count > 0 && pattern.StopDistances.Count > 0
        && distance <= pattern.StopDistances[0] + _prediction.AtTerminusMeters
        && observed < ServiceTime.StartOfDay(trip.ServiceDate, _zone).AddSeconds(trip.StopTimes[0].DepartureSeconds);

    /// <summary>
    /// When a bus standing at its origin can leave: the time it arrived at the terminus plus the layover, for a bus that
    /// switched to a trip starting at the terminus where it waits. Null otherwise.
    /// </summary>
    private DateTimeOffset? ReadyAt(VehicleTrack track, TripRef tripRef, Trip trip)
    {
        if (track.TerminusArrival is not { } arrival || arrival.Trip == tripRef
            || !Network.Stops.TryGetValue(arrival.StopAtcoCode, out var waitingAt)
            || !Network.Stops.TryGetValue(trip.StopTimes[0].StopAtcoCode, out var origin)
            || Polylines.DistanceMeters(waitingAt.Lat, waitingAt.Lon, origin.Lat, origin.Lon) > _prediction.AtTerminusMeters)
        {
            return null;
        }

        return arrival.At + _prediction.LayoverFor(track.Vehicle.Operator);
    }

    private static void AddByStop(Dictionary<string, List<StopEta>> byStop, IReadOnlyList<StopEta> etas)
    {
        foreach (var eta in etas)
        {
            if (!byStop.TryGetValue(eta.StopAtcoCode, out var list))
            {
                byStop[eta.StopAtcoCode] = list = [];
            }

            list.Add(eta);
        }
    }

    // --- Passed stops ---------------------------------------------------------------------------------------------

    /// <summary>
    /// Keeps how far a track really advanced on its trip once it lets go of it. Only real advances count: a seed is a guess,
    /// and a track whose delay is implausible is likely a wrong match, so neither hides stops the trip's real bus has yet to
    /// reach.
    /// </summary>
    private void KeepFurthest(VehicleTrack track)
    {
        if (track.Trip is not { } trip || track.PatternId is not { } patternId || track.DelayImplausible
            || track.AdvancedMeters <= 0)
        {
            return;
        }

        if (!_furthest.TryGetValue(trip, out var known) || known.PatternId != patternId || track.AdvancedMeters > known.Distance)
        {
            _furthest[trip] = (patternId, track.AdvancedMeters);
        }
    }

    /// <summary>
    /// Whether a vehicle already got beyond the stop on this trip, whoever drives it now: what earlier holders kept (see
    /// <see cref="KeepFurthest"/>) and how far the current holder really advanced, unless its delay is implausible.
    /// </summary>
    private bool IsPassed(Trip trip, int stopIndex)
    {
        if (!Network.Patterns.TryGetValue(trip.PatternId, out var pattern) || stopIndex >= pattern.StopDistances.Count)
        {
            return false;
        }

        var tripRef = new TripRef(trip.TripId, trip.ServiceDate);
        var furthest = _furthest.TryGetValue(tripRef, out var kept) && kept.PatternId == trip.PatternId ? kept.Distance : 0;
        if (_holders.TryGetValue(tripRef, out var holder) && _tracks.TryGetValue(holder, out var track)
            && track.Trip == tripRef && track.PatternId == trip.PatternId && !track.DelayImplausible)
        {
            furthest = Math.Max(furthest, track.AdvancedMeters);
        }

        return pattern.StopDistances[stopIndex] <= furthest - _prediction.PassedStopMeters;
    }

    /// <summary>Forgets a trip an hour after its last scheduled arrival.</summary>
    private void ForgetFinishedTrips(DateTimeOffset now)
    {
        List<TripRef>? done = null;
        foreach (var tripRef in _furthest.Keys)
        {
            if (!Network.Trips.TryGetValue(tripRef, out var trip)
                || ServiceTime.StartOfDay(trip.ServiceDate, _zone).AddSeconds(trip.StopTimes[^1].ArrivalSeconds) + TimeSpan.FromHours(1) < now)
            {
                (done ??= []).Add(tripRef);
            }
        }

        if (done is not null)
        {
            foreach (var tripRef in done)
            {
                _furthest.Remove(tripRef);
            }
        }
    }

    // --- The terminus ---------------------------------------------------------------------------------------------

    private bool NearTerminus(TerminusArrival arrival, VehiclePing ping) =>
        Network.Stops.TryGetValue(arrival.StopAtcoCode, out var stop)
        && Polylines.DistanceMeters(stop.Lat, stop.Lon, ping.Lat, ping.Lon) <= _prediction.AtTerminusMeters;

    /// <summary>
    /// Records the arrival when a bus first comes within reach of its trip's last stop (<paramref name="before"/> is where it
    /// was, null for a seed: a bus first seen at the terminus has no known arrival). An arrival already held is kept: it is
    /// dropped only when the bus leaves <see cref="PredictionOptions.AtTerminusMeters"/> of the stop (see Process), since a
    /// stand can lie some way along the next trip's route and the bus is still waiting there.
    /// </summary>
    private void NoteTerminus(VehicleTrack track, Pattern pattern, VehiclePing ping, double? before)
    {
        if (track.Trip is not { } tripRef || track.TerminusArrival is not null)
        {
            return;
        }

        var lastStop = pattern.StopDistances[^1];
        if (before is { } was && was < lastStop - _options.EndOfTripMeters
            && track.DistanceAlongPattern >= lastStop - _options.EndOfTripMeters)
        {
            track.TerminusArrival = new TerminusArrival(tripRef, pattern.StopAtcoCodes[^1], ping.RecordedAt);
        }
    }

    // --- Next trip at the terminus --------------------------------------------------------------------------------

    /// <summary>
    /// A guess, never a claim: recomputed every tick from the tracks, holds no trip, emits no passages and never blocks a
    /// match. For a bus waiting at the end of trip A that arrived too late to leave on time on A's next trip in the block,
    /// B, B shows when the bus can leave rather than its scheduled time.
    /// </summary>
    private InferredTrips InferNextTrips(DateTimeOffset now, HashSet<TripRef> liveTrips, MatchStats stats)
    {
        var result = new InferredTrips([], []);
        var current = new Dictionary<VehicleId, Inference>();
        foreach (var track in _tracks.Values)
        {
            if (track.TerminusArrival is not { } arrival || track.State != TrackState.Matched || track.Trip != arrival.Trip
                || track.LastPing is not { } ping || !_prediction.InfersFor(track.Vehicle.Operator)
                || !Network.NextInBlock.TryGetValue(arrival.Trip, out var next)
                || liveTrips.Contains(next) || _holders.ContainsKey(next)
                || !Network.Trips.TryGetValue(next, out var nextTrip))
            {
                continue;
            }

            var ready = arrival.At + _prediction.LayoverFor(track.Vehicle.Operator);
            var scheduled = ServiceTime.StartOfDay(nextTrip.ServiceDate, _zone).AddSeconds(nextTrip.StopTimes[0].DepartureSeconds);
            if (ready <= scheduled)
            {
                continue; // it arrived in time: an ordinary scheduled departure
            }

            if (ready - scheduled > _prediction.MaxInferredDelay || now > ready + _prediction.InferredDropAfter)
            {
                continue;
            }

            var progress = new TripProgress(
                nextTrip, 0, arrival.At, 0, Math.Max(0, (int)(now - ping.RecordedAt).TotalSeconds), ready);
            var etas = predictor.Predict(progress, Network, now);
            if (etas.Count == 0)
            {
                continue;
            }

            current[track.Vehicle] = new Inference(arrival.Trip, next);
            result.Trips.Add(next);
            AddByStop(result.ByStop, etas.Select(e => e with { Source = EtaSource.Inferred }).ToList());
            if (!_inferences.TryGetValue(track.Vehicle, out var before) || before.Next != next)
            {
                stats.For(track.Vehicle.Operator).InferredTrips++;
            }
        }

        foreach (var (vehicle, inference) in _inferences)
        {
            if (!current.ContainsKey(vehicle))
            {
                CountInferenceEnd(vehicle, inference, stats.For(vehicle.Operator));
            }
        }

        _inferences = current;
        return result;
    }

    /// <summary>How an inference that held last tick ended, from what the vehicle's track says now.</summary>
    private void CountInferenceEnd(VehicleId vehicle, Inference inference, OperatorStats op)
    {
        if (!_tracks.TryGetValue(vehicle, out var track))
        {
            op.InferenceLost++;
        }
        else if (track.Trip == inference.Next)
        {
            op.InferenceConfirmed++;
        }
        else if (track.Trip is not null && track.Trip != inference.From)
        {
            op.InferenceRouteChange++;
        }
        else if (track.State is TrackState.Stale or TrackState.Lost)
        {
            op.InferenceLost++;
        }
        else if (track.TerminusArrival is null)
        {
            op.InferenceDepot++;
        }
        else if (track.Trip is null)
        {
            op.InferenceRouteChange++; // its key moved on to a trip nothing matched
        }
        else if (_holders.TryGetValue(inference.Next, out var holder) && holder != vehicle)
        {
            op.InferenceTaken++;
        }
        else
        {
            op.InferenceExpired++;
        }
    }

    // --- Step 6: boards -------------------------------------------------------------------------------------------

    /// <summary>
    /// A board per scope stop over <c>[now, now + horizon]</c>: the live ETAs, then the inferred ones, then the timetable
    /// for every trip that is neither (leaving out the stops a vehicle already passed). Ordered by expected time, then trip id.
    /// </summary>
    private (Dictionary<string, IReadOnlyList<Departure>> Departures, int LiveTrips) BuildBoards(
        DateTimeOffset now, LiveTrips live, InferredTrips inferred, MatchStats stats)
    {
        ForgetFinishedTrips(now);

        var end = now + _prediction.BoardHorizon;
        var boards = new Dictionary<string, IReadOnlyList<Departure>>();
        foreach (var stop in Network.ScopeStops)
        {
            var board = new List<Departure>();
            AddEtas(board, live.ByStop, stop, end, stats);
            AddEtas(board, inferred.ByStop, stop, end, stats);
            foreach (var departure in Network.ScheduledDepartures(stop, now, end))
            {
                var trip = departure.Trip;
                var tripRef = new TripRef(trip.TripId, trip.ServiceDate);
                if (live.Trips.Contains(tripRef) || inferred.Trips.Contains(tripRef) || IsPassed(trip, departure.StopIndex))
                {
                    continue;
                }

                board.Add(new Departure(
                    trip.TripId, trip.Operator, trip.Line, trip.Headsign, departure.At, departure.At,
                    EtaSource.Schedule, null, null, departure.StopIndex));
                stats.For(trip.Operator).BoardSchedule++;
            }

            if (board.Count > 0)
            {
                board.Sort(static (x, y) =>
                {
                    var c = x.Expected.CompareTo(y.Expected);
                    return c != 0 ? c : string.CompareOrdinal(x.TripId, y.TripId);
                });
                boards[stop] = board;
            }
        }

        return (boards, live.Trips.Count);
    }

    private void AddEtas(
        List<Departure> board, Dictionary<string, List<StopEta>> byStop, string stop, DateTimeOffset end, MatchStats stats)
    {
        if (!byStop.TryGetValue(stop, out var etas))
        {
            return;
        }

        foreach (var eta in etas)
        {
            if (eta.Expected > end || !Network.Trips.TryGetValue(eta.Trip, out var trip))
            {
                continue;
            }

            board.Add(new Departure(
                trip.TripId, trip.Operator, trip.Line, trip.Headsign, eta.Scheduled, eta.Expected,
                eta.Source, eta.SecondsSinceLastPing, eta.UncertaintySeconds, eta.StopIndex));
            var op = stats.For(trip.Operator);
            if (eta.Source == EtaSource.Live)
            {
                op.BoardLive++;
            }
            else
            {
                op.BoardInferred++;
            }
        }
    }
}
