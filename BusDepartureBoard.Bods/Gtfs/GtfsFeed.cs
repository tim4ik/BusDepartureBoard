using BusDepartureBoard.Domain;

namespace BusDepartureBoard.Bods.Gtfs;

/// <summary>One row of stop_times.txt. Times are service-day seconds, or -1 when the feed left them blank.</summary>
internal readonly record struct RawStopTime(
    string StopId,
    int Sequence,
    int Arrival,
    int Departure,
    int PickupType,
    int DropOffType,
    bool IsTimepoint);

/// <summary>A trip from trips.txt joined to its route and operator. <see cref="Rows"/> is filled only for kept trips.</summary>
internal sealed class GtfsTripRecord
{
    public required string TripId { get; init; }
    public required string ServiceId { get; init; }
    public required string Operator { get; init; }
    public required string Line { get; init; }

    /// <summary>Runs on at least one date in the loaded window.</summary>
    public bool Active { get; init; }

    public string Headsign { get; init; } = "";
    public string? DirectionId { get; init; }
    public string? BlockId { get; init; }
    public string? VehicleJourneyCode { get; init; }
    public string? ShapeId { get; init; }

    /// <summary>Calls at a stop inside the scope box (on any date, active or not).</summary>
    public bool TouchesScope { get; set; }

    public List<RawStopTime> Rows { get; } = [];
}

/// <summary>Counters for the load report and freshness warnings.</summary>
internal sealed class GtfsLoadStats
{
    public int TripsInFile { get; set; }
    public int StopTimeRows { get; set; }

    /// <summary>stop_times rows of kept trips that name a stop missing from stops.txt (dropped).</summary>
    public int UnknownStopRows { get; set; }

    public HashSet<string> OperatorsWithScopeTrips { get; } = new(StringComparer.Ordinal);
    public int ScopeServices { get; set; }

    /// <summary>In-scope services whose weekly rule ends within a week of the service date.</summary>
    public int ScopeServicesEndingSoon { get; set; }
}

/// <summary>What the reader pulled out of the zip: only what the network builder needs.</summary>
internal sealed class GtfsFeed
{
    public DateOnly? FileDate { get; init; }

    /// <summary>NOC to operator name.</summary>
    public required Dictionary<string, string> Operators { get; init; }

    public required Dictionary<string, Stop> Stops { get; init; }
    public required HashSet<string> ScopeStops { get; init; }
    public required ServiceCalendar Calendar { get; init; }

    /// <summary>Trips that touch the scope box and run on a date in the window, with all their stop rows.</summary>
    public required List<GtfsTripRecord> Trips { get; init; }

    public required Dictionary<string, (double Lat, double Lon)[]> Shapes { get; init; }
    public required GtfsLoadStats Stats { get; init; }
}
