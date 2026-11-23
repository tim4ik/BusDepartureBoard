namespace BusDepartureBoard.Domain;

public sealed record Stop(string AtcoCode, string Name, double Lat, double Lon);

/// <summary>Trips with the same stop sequence share one pattern. Polyline is [lat, lon] pairs in order.</summary>
public sealed record Pattern(
    string Id,
    IReadOnlyList<string> StopAtcoCodes,
    IReadOnlyList<(double Lat, double Lon)> Polyline,
    IReadOnlyList<double> StopDistances);

/// <summary>Stop times are held as service-day seconds (see <see cref="ServiceTime"/>).</summary>
public sealed record TripStopTime(string StopAtcoCode, int ArrivalSeconds, int DepartureSeconds, bool IsTimepoint);

public sealed record Trip(
    string TripId,
    string Operator,
    string Line,
    string? Direction,
    string PatternId,
    DateOnly ServiceDate,
    IReadOnlyList<TripStopTime> StopTimes);

/// <summary>Directed stop pair; the key for learned travel times and stable across timetable revisions.</summary>
public readonly record struct Link(string FromAtco, string ToAtco);

/// <summary>Immutable; one per service date and import.</summary>
public sealed class Network
{
    public required string Version { get; init; }
    public required DateOnly ServiceDate { get; init; }
    public IReadOnlyDictionary<string, Stop> Stops { get; init; } = new Dictionary<string, Stop>();
    public IReadOnlyDictionary<string, Pattern> Patterns { get; init; } = new Dictionary<string, Pattern>();
    public IReadOnlyDictionary<string, Trip> Trips { get; init; } = new Dictionary<string, Trip>();

    public static Network Empty(DateOnly serviceDate, string version = "empty") =>
        new() { Version = version, ServiceDate = serviceDate };
}
