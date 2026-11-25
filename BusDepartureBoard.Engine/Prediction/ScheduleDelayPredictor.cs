using BusDepartureBoard.Domain;

namespace BusDepartureBoard.Engine.Prediction;

/// <summary>
/// MVP predictor: the engine measures the delay (the ping's recorded-at minus the scheduled time at the bus's distance), and
/// this shifts the downstream stops by it. An early bus is assumed to wait at its next timing point. Pure: no clock, no I/O.
/// </summary>
public sealed class ScheduleDelayPredictor(TimeZoneInfo? zone = null, PredictionOptions? options = null) : IEtaPredictor
{
    private readonly TimeZoneInfo _zone = zone ?? TimeZoneInfo.FindSystemTimeZoneById("Europe/London");
    private readonly PredictionOptions _options = options ?? new PredictionOptions();

    /// <summary>
    /// One <see cref="StopEta"/> per boardable stop the bus has yet to leave. Nothing when the delay is not believable (a
    /// wrong match is likelier than a bus that far off) or the trip is unknown.
    /// </summary>
    public IReadOnlyList<StopEta> Predict(TripProgress p, Network net, DateTimeOffset now)
    {
        var trip = p.Trip;
        if (!net.Patterns.TryGetValue(trip.PatternId, out var pattern))
        {
            return [];
        }

        var delay = p.DelaySeconds;
        if (!IsBelievable(delay, _options))
        {
            return [];
        }

        var times = trip.StopTimes;
        var distances = pattern.StopDistances;
        var count = Math.Min(times.Count, distances.Count);
        var start = ServiceTime.StartOfDay(trip.ServiceDate, _zone);
        var d = p.DistanceAlongRoute;
        var passedBy = _options.PassedStopMeters;

        // A bus still at its origin cannot leave before it is ready. Its stand can lie a little along the route from the
        // first stop, so "at the origin" is the terminus radius, not the passed-stop distance.
        if (p.ReadyAt is { } ready && count > 0 && d <= distances[0] + _options.AtTerminusMeters)
        {
            delay = Math.Max(delay, (ready - start.AddSeconds(times[0].DepartureSeconds)).TotalSeconds);
        }

        // Downstream: every stop the bus has not pulled away from. The stop it is standing at is still due.
        var first = 0;
        while (first < count && distances[first] <= d - passedBy)
        {
            first++;
        }

        // An early bus waits at the first timing point at or after it, that stop included.
        var timing = first;
        while (timing < count && !times[timing].IsTimepoint)
        {
            timing++;
        }

        var tripRef = new TripRef(trip.TripId, trip.ServiceDate);
        var etas = new List<StopEta>(count - first);
        for (var i = first; i < count; i++)
        {
            if (!times[i].CanBoard)
            {
                continue;
            }

            var shift = i >= timing ? Math.Max(delay, 0) : delay;
            var scheduled = start.AddSeconds(times[i].DepartureSeconds);
            var expected = scheduled.AddSeconds(shift);
            etas.Add(new StopEta(
                tripRef, times[i].StopAtcoCode, i, scheduled, expected < now ? now : expected,
                EtaSource.Live, p.SecondsSinceLastPing, UncertaintySeconds: null));
        }

        return etas;
    }

    /// <summary>Whether a delay is a real bus's rather than a wrong match's.</summary>
    public static bool IsBelievable(double delaySeconds, PredictionOptions options) =>
        delaySeconds >= -options.MaxEarlyDelay.TotalSeconds && delaySeconds <= options.MaxLateDelay.TotalSeconds;
}
