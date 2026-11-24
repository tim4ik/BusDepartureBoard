namespace BusDepartureBoard.Domain;

public sealed record Stop(string AtcoCode, string Name, double Lat, double Lon);

/// <summary>Trips with the same stop sequence and shape share one pattern. Polyline is [lat, lon] pairs in order.</summary>
public sealed record Pattern(
    string Id,
    IReadOnlyList<string> StopAtcoCodes,
    IReadOnlyList<(double Lat, double Lon)> Polyline,
    IReadOnlyList<double> StopDistances);

/// <summary>
/// Stop times are held as service-day seconds (see <see cref="ServiceTime"/>). <paramref name="CanBoard"/> is false
/// for set-down-only stops and for a trip's last stop, so they stay off departure boards.
/// </summary>
public sealed record TripStopTime(
    string StopAtcoCode,
    int ArrivalSeconds,
    int DepartureSeconds,
    bool IsTimepoint,
    bool CanBoard = true);

/// <summary>
/// One run on one service date. The same timetable on different dates shares <see cref="StopTimes"/>.
/// <paramref name="Direction"/> is the raw GTFS <c>direction_id</c> (<c>"0"</c>/<c>"1"</c>), not a SIRI value.
/// </summary>
public sealed record Trip(
    string TripId,
    string Operator,
    string Line,
    string? Direction,
    string Headsign,
    string? BlockId,
    string? VehicleJourneyCode,
    string PatternId,
    DateOnly ServiceDate,
    IReadOnlyList<TripStopTime> StopTimes);

/// <summary>Directed stop pair; the key for learned travel times and stable across timetable revisions.</summary>
public readonly record struct Link(string FromAtco, string ToAtco);

/// <summary>One scheduled boarding at a stop. <paramref name="StopIndex"/> is the position in <c>Trip.StopTimes</c>.</summary>
public readonly record struct ScheduledDeparture(Trip Trip, int StopIndex, DateTimeOffset At);

/// <summary>
/// The Block 4 matcher key: operator, line, origin stop and the origin's scheduled departure as a UTC instant.
/// An instant (not seconds) so a lookup needs no service-date arithmetic.
/// </summary>
public readonly record struct OriginKey(string Operator, string Line, string OriginStop, DateTimeOffset Departure);

/// <summary>Immutable; one per service date and import.</summary>
public sealed class Network
{
    public required string Version { get; init; }
    public required DateOnly ServiceDate { get; init; }

    /// <summary>Date of the GTFS export this network was built from; null for an empty network.</summary>
    public DateOnly? SourceFileDate { get; init; }

    /// <summary>Every stop a loaded trip calls at, including ones outside the scope box (whole trips are kept).</summary>
    public IReadOnlyDictionary<string, Stop> Stops { get; init; } = new Dictionary<string, Stop>();

    /// <summary>Stops inside the scope's bounding box: the ones that get a board and show up in stop search.</summary>
    public IReadOnlySet<string> ScopeStops { get; init; } = new HashSet<string>();

    /// <summary>NOC to operator name.</summary>
    public IReadOnlyDictionary<string, string> Operators { get; init; } = new Dictionary<string, string>();

    public IReadOnlyDictionary<string, Pattern> Patterns { get; init; } = new Dictionary<string, Pattern>();

    /// <summary>Trips for the day before, the day itself and the day after <see cref="ServiceDate"/>.</summary>
    public IReadOnlyDictionary<TripRef, Trip> Trips { get; init; } = new Dictionary<TripRef, Trip>();

    /// <summary>Scope stop to its boardable departures, sorted by instant. Built once at load.</summary>
    public IReadOnlyDictionary<string, ScheduledDeparture[]> ScheduleByStop { get; init; } =
        new Dictionary<string, ScheduledDeparture[]>();

    /// <summary>Matcher lookup: trips that leave an origin stop at an instant on a line.</summary>
    public IReadOnlyDictionary<OriginKey, IReadOnlyList<TripRef>> TripsByOrigin { get; init; } =
        new Dictionary<OriginKey, IReadOnlyList<TripRef>>();

    /// <summary>The operator's name, or the NOC itself when the feed did not name it.</summary>
    public string OperatorName(string noc) => Operators.GetValueOrDefault(noc, noc);

    /// <summary>The stops inside the scope box. <see cref="Stops"/> also holds the out-of-box stops of whole trips.</summary>
    public IEnumerable<Stop> GetScopeStops() => ScopeStops.Select(atco => Stops[atco]);

    /// <summary>
    /// Scheduled departures from a stop in <c>[from, to)</c>, in time order. Leaves out stops where a passenger can't
    /// board (set-down only, a trip's last stop). Pure: no clock and no I/O.
    /// </summary>
    public IReadOnlyList<ScheduledDeparture> ScheduledDepartures(string stopAtco, DateTimeOffset from, DateTimeOffset to)
    {
        if (!ScheduleByStop.TryGetValue(stopAtco, out var all) || all.Length == 0 || to <= from)
        {
            return [];
        }

        // First entry at or after `from`.
        int lo = 0, hi = all.Length;
        while (lo < hi)
        {
            var mid = (lo + hi) >>> 1;
            if (all[mid].At < from)
            {
                lo = mid + 1;
            }
            else
            {
                hi = mid;
            }
        }

        var result = new List<ScheduledDeparture>();
        for (var i = lo; i < all.Length && all[i].At < to; i++)
        {
            result.Add(all[i]);
        }

        return result;
    }

    public static Network Empty(DateOnly serviceDate, string version = "empty") =>
        new() { Version = version, ServiceDate = serviceDate };
}
