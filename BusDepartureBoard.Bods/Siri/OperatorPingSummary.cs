using BusDepartureBoard.Domain;

namespace BusDepartureBoard.Bods.Siri;

/// <summary>Counts pings per operator and says when a periodic summary line is due.</summary>
internal sealed class OperatorPingSummary(TimeSpan every, DateTimeOffset start)
{
    private readonly Dictionary<string, int> _pingsByOperator = [];
    private DateTimeOffset _lastSummary = start;
    private int _batches;

    public void Add(IReadOnlyList<VehiclePing> pings)
    {
        foreach (var ping in pings)
        {
            _pingsByOperator[ping.Vehicle.Operator] = _pingsByOperator.GetValueOrDefault(ping.Vehicle.Operator) + 1;
        }

        _batches++;
    }

    /// <summary>
    /// When the interval has passed since the last summary, returns the batch count and the per-operator counts (busiest
    /// first, like <c>FYOR=40, EYMS=12</c>) and starts a new interval; otherwise false.
    /// </summary>
    public bool TryTake(DateTimeOffset now, out int batches, out string operators)
    {
        batches = _batches;
        operators = "";
        if (now - _lastSummary < every)
        {
            return false;
        }

        operators = string.Join(", ", _pingsByOperator.OrderByDescending(kv => kv.Value).Select(kv => $"{kv.Key}={kv.Value}"));
        _pingsByOperator.Clear();
        _batches = 0;
        _lastSummary = now;
        return true;
    }
}
