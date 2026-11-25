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
    int? StopIndex = null)
{
    private readonly DateTimeOffset? _shown;

    /// <summary>
    /// The time a rider is shown, which the API sends as <c>expected</c>. The engine sets it by the board's display rule (a
    /// slightly late bus shows its timetable time; see <c>EtaPolicy.ShownTime</c>). Left unset it is <see cref="Expected"/>,
    /// and a copy made with <c>with { Expected = ... }</c> follows the new value.
    /// </summary>
    public DateTimeOffset Shown
    {
        get => _shown ?? Expected;
        init => _shown = value;
    }
}

/// <summary>The one order of everything on a board: by time, then trip id, so the output is stable.</summary>
public static class BoardOrder
{
    public static int Compare(DateTimeOffset xAt, string xTrip, DateTimeOffset yAt, string yTrip)
    {
        var c = xAt.CompareTo(yAt);
        return c != 0 ? c : string.CompareOrdinal(xTrip, yTrip);
    }
}

/// <summary>
/// Immutable; replaced each tick. Generation increments per snapshot and feeds the ETag. Each stop's board is in
/// <see cref="BoardOrder"/> by <see cref="Departure.Shown"/>.
/// </summary>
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
