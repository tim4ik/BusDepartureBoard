using BusDepartureBoard.Domain;

namespace BusDepartureBoard.Engine;

/// <summary>What one tick produced: the new snapshot and the stop passages to persist.</summary>
public sealed record TickResult(DepartureSnapshot Snapshot, IReadOnlyList<StopPassage> Passages);

/// <summary>
/// Owns all mutable state. Single consumer: callers must invoke <see cref="Apply"/> from one thread at a time, so the
/// hot path needs no locks. No I/O and no clock reads: time arrives as an argument.
/// </summary>
public sealed class Engine(Network network, ITripMatcher matcher, IEtaPredictor predictor)
{
    private readonly Dictionary<VehicleId, VehicleTrack> _tracks = [];
    private long _generation;

    public Network Network { get; private set; } = network;

    /// <summary>Swap in a new network (target: versioned atomic swap). Tracks are re-matched on their next ping.</summary>
    public void SetNetwork(Network network) => Network = network;

    public TickResult Apply(PingBatch batch, DateTimeOffset now)
    {
        var passages = new List<StopPassage>();

        // TODO 1. Dedupe on (operator, vehicle, recorded-at); drop pings older than the vehicle's last and pings > 60 s in the future.
        // TODO 2. Update each VehicleTrack (_tracks) via matcher: match if unassigned, project onto the pattern, advance state.
        // TODO 3. Emit a StopPassage for every stop crossed since the previous ping (crossing time interpolated).
        // TODO 4. Mark vehicles with no ping for 120 s stale and 180 s lost.
        // TODO 5. Call predictor for every in-service trip.
        // TODO 6. Build per-stop departures: live predictions merged with schedule-only departures for the next 60 minutes.
        _ = (matcher, predictor, _tracks);

        var snapshot = new DepartureSnapshot(
            ++_generation,
            now,
            // Lag of the data itself: when we fetched minus the newest position it contains.
            FeedLag: batch.Pings.Count == 0 ? null : batch.FetchedAt - batch.Pings.Max(p => p.RecordedAt),
            DeparturesByStop: new Dictionary<string, IReadOnlyList<Departure>>(),
            Vehicles: []);

        return new TickResult(snapshot, passages);
    }
}
