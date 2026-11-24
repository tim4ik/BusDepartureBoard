using BusDepartureBoard.Domain;

namespace BusDepartureBoard.Engine;

/// <summary>
/// One operator's numbers for a tick. The counters add up across ticks; the vehicle counts are a picture of the moment
/// (the newest wins when ticks are added together).
/// </summary>
public sealed class OperatorStats
{
    private readonly int[] _outcomes = new int[Enum.GetValues<MatchOutcome>().Length];

    // Pings.
    public int FreshPings { get; set; }
    public int RepeatsDropped { get; set; }
    public int StaleOnArrivalDropped { get; set; }
    public int FutureDropped { get; set; }

    // Tracking.
    public int OffRoutePings { get; set; }
    public int Unmatches { get; set; }
    public int BackwardJumps { get; set; }
    public int Passages { get; set; }

    // Predictions: trips with a live ETA now, and delays too big to believe (a counter).
    public int LiveTrips { get; set; }
    public int ImplausibleDelays { get; set; }

    // Departures on the boards now, by where their time comes from.
    public int BoardLive { get; set; }
    public int BoardInferred { get; set; }
    public int BoardSchedule { get; set; }

    // Next-trip inference at a terminus: how many started and how each one ended.
    public int InferredTrips { get; set; }
    public int InferenceConfirmed { get; set; }
    public int InferenceRouteChange { get; set; }
    public int InferenceDepot { get; set; }
    public int InferenceTaken { get; set; }
    public int InferenceExpired { get; set; }
    public int InferenceLost { get; set; }

    // Vehicles now: tracked (not lost), fresh (not stale), fresh with a key, fresh and matched.
    public int Vehicles { get; set; }
    public int FreshVehicles { get; set; }
    public int KeyedVehicles { get; set; }
    public int MatchedVehicles { get; set; }

    public int Outcome(MatchOutcome outcome) => _outcomes[(int)outcome];

    public void CountOutcome(MatchOutcome outcome) => _outcomes[(int)outcome]++;

    /// <summary>Matched over fresh vehicles with a key; null when none has one.</summary>
    public double? MatchRate => KeyedVehicles == 0 ? null : (double)MatchedVehicles / KeyedVehicles;

    public void Add(OperatorStats other)
    {
        FreshPings += other.FreshPings;
        RepeatsDropped += other.RepeatsDropped;
        StaleOnArrivalDropped += other.StaleOnArrivalDropped;
        FutureDropped += other.FutureDropped;
        OffRoutePings += other.OffRoutePings;
        Unmatches += other.Unmatches;
        BackwardJumps += other.BackwardJumps;
        Passages += other.Passages;
        ImplausibleDelays += other.ImplausibleDelays;
        InferredTrips += other.InferredTrips;
        InferenceConfirmed += other.InferenceConfirmed;
        InferenceRouteChange += other.InferenceRouteChange;
        InferenceDepot += other.InferenceDepot;
        InferenceTaken += other.InferenceTaken;
        InferenceExpired += other.InferenceExpired;
        InferenceLost += other.InferenceLost;
        for (var i = 0; i < _outcomes.Length; i++)
        {
            _outcomes[i] += other._outcomes[i];
        }

        Vehicles = other.Vehicles;
        FreshVehicles = other.FreshVehicles;
        KeyedVehicles = other.KeyedVehicles;
        MatchedVehicles = other.MatchedVehicles;
        LiveTrips = other.LiveTrips;
        BoardLive = other.BoardLive;
        BoardInferred = other.BoardInferred;
        BoardSchedule = other.BoardSchedule;
    }

    internal void ClearVehicles() =>
        Vehicles = FreshVehicles = KeyedVehicles = MatchedVehicles = LiveTrips = BoardLive = BoardInferred = BoardSchedule = 0;
}

/// <summary>Per-operator counts for one tick; <see cref="Add"/> sums ticks for the once-a-minute log line.</summary>
public sealed class MatchStats
{
    private readonly Dictionary<string, OperatorStats> _byOperator = new(StringComparer.Ordinal);

    public IReadOnlyDictionary<string, OperatorStats> ByOperator => _byOperator;

    public OperatorStats For(string op)
    {
        if (!_byOperator.TryGetValue(op, out var stats))
        {
            _byOperator[op] = stats = new OperatorStats();
        }

        return stats;
    }

    public void Add(MatchStats other)
    {
        // Every operator with a vehicle that is not lost is in a tick's stats, so one the newer tick leaves out has none.
        foreach (var (op, stats) in _byOperator)
        {
            if (!other._byOperator.ContainsKey(op))
            {
                stats.ClearVehicles();
            }
        }

        foreach (var (op, stats) in other._byOperator)
        {
            For(op).Add(stats);
        }
    }

    public void Clear() => _byOperator.Clear();
}
