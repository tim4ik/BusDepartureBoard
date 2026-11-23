using BusDepartureBoard.Domain;

namespace BusDepartureBoard.Engine;

/// <summary>MVP predictor: interpolate the scheduled time at d, take delay = recorded-at - sched(d), shift downstream stops.</summary>
public sealed class ScheduleDelayPredictor : IEtaPredictor
{
    public IReadOnlyList<StopEta> Predict(TripProgress p, Network net, DateTimeOffset now) =>
        throw new NotImplementedException("Build order block 5: predictor and snapshot.");
}
