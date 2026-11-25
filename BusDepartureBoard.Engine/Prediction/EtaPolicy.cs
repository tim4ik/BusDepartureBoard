using BusDepartureBoard.Domain;

namespace BusDepartureBoard.Engine.Prediction;

/// <summary>
/// The engine's rules about delays and what a rider sees, whatever <see cref="IEtaPredictor"/> is plugged in. The engine
/// applies them around the predictor call, and a predictor may use them too, so a new predictor cannot quietly change the
/// "prefer no ETA over a wrong one" bias.
/// </summary>
public static class EtaPolicy
{
    /// <summary>
    /// Whether a delay is a real bus's rather than a wrong match's: no more than <see cref="PredictionOptions.MaxEarlyDelay"/>
    /// early and no more than <see cref="PredictionOptions.MaxLateDelay"/> late.
    /// </summary>
    public static bool IsBelievable(double delaySeconds, PredictionOptions options) =>
        delaySeconds >= -options.MaxEarlyDelay.TotalSeconds && delaySeconds <= options.MaxLateDelay.TotalSeconds;

    /// <summary>
    /// Whether a bus at <paramref name="distanceAlong"/> is still at its trip's origin: within
    /// <see cref="PredictionOptions.AtTerminusMeters"/> of the first stop along the route, since a stand can lie a little
    /// beyond the stop.
    /// </summary>
    public static bool IsAtOrigin(Pattern pattern, double distanceAlong, PredictionOptions options) =>
        pattern.StopDistances.Count > 0 && distanceAlong <= pattern.StopDistances[0] + options.AtTerminusMeters;

    /// <summary>
    /// The time a rider should be shown. A live or inferred bus no more than <see cref="PredictionOptions.LateGrace"/> late
    /// shows its scheduled time, because a delay that small is likely to be caught up. An early bus keeps its real time:
    /// showing the schedule for it would make riders miss it.
    /// </summary>
    public static DateTimeOffset ShownTime(
        DateTimeOffset scheduled, DateTimeOffset expected, EtaSource source, PredictionOptions options) =>
        source != EtaSource.Schedule && expected > scheduled && expected - scheduled <= options.LateGrace
            ? scheduled
            : expected;
}
