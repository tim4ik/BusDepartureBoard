using BusDepartureBoard.Domain;

namespace BusDepartureBoard.Engine;

/// <summary>
/// MVP matching strategy: (line or published line name, origin stop, origin aimed departure ±1 min, service date).
/// Direction is ignored because its encoding varies by supplier. Ambiguous or failed matches return null.
/// </summary>
public sealed class LineOriginTimeMatcher : ITripMatcher
{
    public TripRef? Match(VehiclePing ping, Network net, VehicleTrack? prior) =>
        throw new NotImplementedException("Build order block 4: matcher and progress tracking.");
}
