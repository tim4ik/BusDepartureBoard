using BusDepartureBoard.Domain;

namespace BusDepartureBoard.Engine;

/// <summary>
/// One operator's numbers for a tick. Counters add up across ticks; gauges are a picture of the moment (the newest wins when
/// ticks are added together). Each number is a slot in one of two arrays, so <see cref="Add"/> and the clearing of gauges
/// cover a new number without being edited: adding one means adding its enum member and its property.
/// </summary>
public sealed class OperatorStats
{
    private enum Counter
    {
        FreshPings, RepeatsDropped, StaleOnArrivalDropped, FutureDropped,
        OffRoutePings, Unmatches, BackwardJumps, Passages,
        ImplausibleDelays,
        InferredTrips, InferenceConfirmed, InferenceRouteChange, InferenceDepot, InferenceTaken, InferenceExpired, InferenceLost,
    }

    private enum Gauge
    {
        Vehicles, FreshVehicles, KeyedVehicles, MatchedVehicles,
        LiveTrips,
        BoardLive, BoardInferred, BoardSchedule,
    }

    private readonly int[] _counters = new int[Enum.GetValues<Counter>().Length];
    private readonly int[] _gauges = new int[Enum.GetValues<Gauge>().Length];
    private readonly int[] _outcomes = new int[Enum.GetValues<MatchOutcome>().Length];

    private ref int C(Counter c) => ref _counters[(int)c];

    private ref int G(Gauge g) => ref _gauges[(int)g];

    // Pings (counters).
    public int FreshPings { get => C(Counter.FreshPings); set => C(Counter.FreshPings) = value; }
    public int RepeatsDropped { get => C(Counter.RepeatsDropped); set => C(Counter.RepeatsDropped) = value; }
    public int StaleOnArrivalDropped { get => C(Counter.StaleOnArrivalDropped); set => C(Counter.StaleOnArrivalDropped) = value; }
    public int FutureDropped { get => C(Counter.FutureDropped); set => C(Counter.FutureDropped) = value; }

    // Tracking (counters).
    public int OffRoutePings { get => C(Counter.OffRoutePings); set => C(Counter.OffRoutePings) = value; }
    public int Unmatches { get => C(Counter.Unmatches); set => C(Counter.Unmatches) = value; }
    public int BackwardJumps { get => C(Counter.BackwardJumps); set => C(Counter.BackwardJumps) = value; }
    public int Passages { get => C(Counter.Passages); set => C(Counter.Passages) = value; }

    // Predictions: trips with a live ETA now (a gauge), and delays too big to believe (a counter).
    public int LiveTrips { get => G(Gauge.LiveTrips); set => G(Gauge.LiveTrips) = value; }
    public int ImplausibleDelays { get => C(Counter.ImplausibleDelays); set => C(Counter.ImplausibleDelays) = value; }

    // Departures on the boards now, by where their time comes from (gauges).
    public int BoardLive { get => G(Gauge.BoardLive); set => G(Gauge.BoardLive) = value; }
    public int BoardInferred { get => G(Gauge.BoardInferred); set => G(Gauge.BoardInferred) = value; }
    public int BoardSchedule { get => G(Gauge.BoardSchedule); set => G(Gauge.BoardSchedule) = value; }

    // Next-trip inference at a terminus: how many started and how each one ended (counters).
    public int InferredTrips { get => C(Counter.InferredTrips); set => C(Counter.InferredTrips) = value; }
    public int InferenceConfirmed { get => C(Counter.InferenceConfirmed); set => C(Counter.InferenceConfirmed) = value; }
    public int InferenceRouteChange { get => C(Counter.InferenceRouteChange); set => C(Counter.InferenceRouteChange) = value; }
    public int InferenceDepot { get => C(Counter.InferenceDepot); set => C(Counter.InferenceDepot) = value; }
    public int InferenceTaken { get => C(Counter.InferenceTaken); set => C(Counter.InferenceTaken) = value; }
    public int InferenceExpired { get => C(Counter.InferenceExpired); set => C(Counter.InferenceExpired) = value; }
    public int InferenceLost { get => C(Counter.InferenceLost); set => C(Counter.InferenceLost) = value; }

    // Vehicles now: tracked (not lost), fresh (not stale), fresh with a key, fresh and matched (gauges).
    public int Vehicles { get => G(Gauge.Vehicles); set => G(Gauge.Vehicles) = value; }
    public int FreshVehicles { get => G(Gauge.FreshVehicles); set => G(Gauge.FreshVehicles) = value; }
    public int KeyedVehicles { get => G(Gauge.KeyedVehicles); set => G(Gauge.KeyedVehicles) = value; }
    public int MatchedVehicles { get => G(Gauge.MatchedVehicles); set => G(Gauge.MatchedVehicles) = value; }

    public int Outcome(MatchOutcome outcome) => _outcomes[(int)outcome];

    public void CountOutcome(MatchOutcome outcome) => _outcomes[(int)outcome]++;

    /// <summary>Matched over fresh vehicles with a key; null when none has one.</summary>
    public double? MatchRate => KeyedVehicles == 0 ? null : (double)MatchedVehicles / KeyedVehicles;

    /// <summary>Adds <paramref name="other"/>'s counters and outcomes to these, and takes its gauges.</summary>
    public void Add(OperatorStats other)
    {
        for (var i = 0; i < _counters.Length; i++)
        {
            _counters[i] += other._counters[i];
        }

        for (var i = 0; i < _outcomes.Length; i++)
        {
            _outcomes[i] += other._outcomes[i];
        }

        Array.Copy(other._gauges, _gauges, _gauges.Length);
    }

    internal void ClearVehicles() => Array.Clear(_gauges);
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
