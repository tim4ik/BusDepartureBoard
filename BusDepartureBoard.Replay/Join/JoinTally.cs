using BusDepartureBoard.Domain;

namespace BusDepartureBoard.Replay.Join;

/// <summary>
/// One operator's join results: how its pings key into the network, and what the SIRI fields correspond to in GTFS.
/// Call <see cref="Observe"/> once per ping.
/// </summary>
internal sealed class JoinTally
{
    public int Pings { get; private set; }

    /// <summary>Pings with a line, an origin and an origin departure time: the ones that can form a matcher key.</summary>
    public int Keyed { get; private set; }

    public int One { get; private set; }
    public int Zero { get; private set; }
    public int Several { get; private set; }

    // Why a keyed ping found no trip.
    public int ZeroUnknownOrigin { get; private set; }
    public int ZeroUnknownLine { get; private set; }
    public int ZeroTimeMismatch { get; private set; }

    public int OriginSeen { get; private set; }
    public int OriginKnown { get; private set; }
    public int JourneyRefSeen { get; private set; }
    public int JourneyRefEqualsCode { get; private set; }
    public int BlockRefSeen { get; private set; }
    public int BlockRefEqualsBlockId { get; private set; }

    /// <summary>
    /// How the direction the SIRI feed gave pairs with the GTFS direction, over pings that found exactly one trip. A ping whose
    /// <c>DirectionRef</c> has no outbound/inbound meaning carries none, so it is not paired.
    /// </summary>
    public Dictionary<(TravelDirection Siri, TravelDirection Gtfs), int> Directions { get; } = [];

    public void Observe(VehiclePing ping, Network network, IReadOnlySet<(string Operator, string Line)> linesByOperator)
    {
        Pings++;
        CountOrigin(ping, network);
        if (ping.JourneyRef is not null)
        {
            JourneyRefSeen++;
        }

        if (ping.BlockRef is not null)
        {
            BlockRefSeen++;
        }

        if (ping.Line is null || ping.OriginStop is null || ping.OriginAimedDeparture is null)
        {
            return;
        }

        Keyed++;
        var key = new OriginKey(ping.Vehicle.Operator, ping.Line, ping.OriginStop, ping.OriginAimedDeparture.Value.ToUniversalTime());
        network.TripsByOrigin.TryGetValue(key, out var refs);
        switch (refs?.Count ?? 0)
        {
            case 0:
                Zero++;
                CountWhyZero(ping, network, linesByOperator);
                return;
            case 1:
                One++;
                break;
            default:
                Several++;
                break;
        }

        CompareWithTrips(ping, refs!.Select(r => network.Trips[r]).ToList());
    }

    private void CountOrigin(VehiclePing ping, Network network)
    {
        if (ping.OriginStop is null)
        {
            return;
        }

        OriginSeen++;
        if (network.Stops.ContainsKey(ping.OriginStop))
        {
            OriginKnown++;
        }
    }

    private void CountWhyZero(VehiclePing ping, Network network, IReadOnlySet<(string Operator, string Line)> linesByOperator)
    {
        if (!network.Stops.ContainsKey(ping.OriginStop!))
        {
            ZeroUnknownOrigin++;
        }
        else if (!linesByOperator.Contains((ping.Vehicle.Operator, ping.Line!)))
        {
            ZeroUnknownLine++;
        }
        else
        {
            ZeroTimeMismatch++;
        }
    }

    private void CompareWithTrips(VehiclePing ping, List<Trip> trips)
    {
        if (trips.Count == 1 && ping.Direction is { } siri && trips[0].Direction is { } gtfs)
        {
            var pair = (siri, gtfs);
            Directions[pair] = Directions.GetValueOrDefault(pair) + 1;
        }

        if (ping.JourneyRef is not null && trips.Any(t => t.VehicleJourneyCode == ping.JourneyRef))
        {
            JourneyRefEqualsCode++;
        }

        if (ping.BlockRef is not null && trips.Any(t => t.BlockId == ping.BlockRef))
        {
            BlockRefEqualsBlockId++;
        }
    }
}
