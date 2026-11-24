namespace BusDepartureBoard.Domain;

/// <summary>
/// One call on a stop's board. <paramref name="StopIndex"/> is the call's index in the trip's stops, which tells the two calls
/// of a route that serves the stop twice apart.
/// </summary>
public sealed record Departure(
    string TripId,
    string Operator,
    string Line,
    string? Destination,
    DateTimeOffset Scheduled,
    DateTimeOffset Expected,
    EtaSource Source,
    int? LastSeenSeconds,
    double? UncertaintySeconds,
    int? StopIndex = null);

/// <summary>Immutable; replaced each tick. Generation increments per snapshot and feeds the ETag.</summary>
public sealed record DepartureSnapshot(
    long Generation,
    DateTimeOffset GeneratedAt,
    TimeSpan? FeedLag,
    IReadOnlyDictionary<string, IReadOnlyList<Departure>> DeparturesByStop,
    IReadOnlyList<VehicleView> Vehicles,
    int LiveTrips = 0)
{
    public static DepartureSnapshot Empty { get; } = new(
        0, DateTimeOffset.MinValue, null,
        new Dictionary<string, IReadOnlyList<Departure>>(), []);
}

/// <summary>A live vehicle for the map, with its match state.</summary>
public sealed record VehicleView(
    VehicleId Vehicle,
    double Lat,
    double Lon,
    double? Bearing,
    string? Line,
    TrackState State,
    string? TripId = null,
    double? DistanceAlongMeters = null,
    double? DelaySeconds = null);
