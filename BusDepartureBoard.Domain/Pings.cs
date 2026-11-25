namespace BusDepartureBoard.Domain;

/// <summary>Vehicle identity is (operator, vehicle ref).</summary>
public readonly record struct VehicleId(string Operator, string VehicleRef);

/// <summary>
/// Canonical vehicle position. Optional feed fields stay nullable; nothing past the adapters sees SIRI names or values.
/// <paramref name="Direction"/> is null when the feed gave none or one with no outbound/inbound meaning (such as clockwise).
/// </summary>
public sealed record VehiclePing(
    VehicleId Vehicle,
    DateTimeOffset RecordedAt,
    double Lat,
    double Lon,
    double? Bearing,
    string? Line,
    string? PublishedLineName,
    TravelDirection? Direction,
    string? OriginStop,
    DateTimeOffset? OriginAimedDeparture,
    string? JourneyRef,
    string? BlockRef);

/// <summary>One feed response worth of pings, stamped with the time it was fetched.</summary>
public sealed record PingBatch(DateTimeOffset FetchedAt, IReadOnlyList<VehiclePing> Pings);
