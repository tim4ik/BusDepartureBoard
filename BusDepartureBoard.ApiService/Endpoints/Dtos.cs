using BusDepartureBoard.Domain;

namespace BusDepartureBoard.ApiService.Endpoints;

// Wire shapes of the API. Times are UTC ISO 8601; the client formats them.

public sealed record OperatorDto(string Noc, string Name);

public sealed record DepartureDto(
    string TripId,
    OperatorDto Operator,
    string Line,
    string? Destination,
    DateTimeOffset Scheduled,
    DateTimeOffset Expected,
    string Source,
    int? LastSeenSeconds,
    double? UncertaintySeconds);

/// <summary>
/// A stop. <c>indicator</c>, <c>street</c>, <c>bearing</c> and <c>locality</c> come from NaPTAN and tell stops that share a
/// name apart (the "Stop RE" on the sign); each is null when NaPTAN has nothing.
/// </summary>
public sealed record StopDto(
    string Atco, string Name, double Lat, double Lon, string? Indicator, string? Street, string? Bearing, string? Locality)
{
    public static StopDto From(Stop s) => new(s.AtcoCode, s.Name, s.Lat, s.Lon, s.Indicator, s.Street, s.Bearing, s.Locality);
}

/// <summary>A GeoJSON FeatureCollection of the live vehicles.</summary>
public sealed record VehicleCollectionDto(string Type, IEnumerable<VehicleFeatureDto> Features);

public sealed record VehicleFeatureDto(string Type, PointDto Geometry, VehiclePropertiesDto Properties);

/// <summary>A GeoJSON point: <c>[lon, lat]</c>.</summary>
public sealed record PointDto(string Type, double[] Coordinates);

public sealed record VehiclePropertiesDto(
    string Operator,
    string Vehicle,
    string? Line,
    double? Bearing,
    string State,
    string? TripId,
    double? DistanceAlong,
    double? DelaySeconds);

public sealed record FeedHealthDto(
    DateTimeOffset? LastFetch,
    DateTimeOffset? LastSuccess,
    int? LastHttpStatus,
    string? LastError,
    int ConsecutiveFailures);

/// <summary>One operator's vehicles in the snapshot and how many of them are matched to a trip.</summary>
public sealed record OperatorHealthDto(int Vehicles, int Matched);

public sealed record HealthDto(
    long Generation,
    DateTimeOffset? LastTick,
    double? FeedLagSeconds,
    int Vehicles,
    double? MatchedRatio,
    int LiveTrips,
    double? LiveShare,
    IReadOnlyDictionary<string, OperatorHealthDto> ByOperator,
    FeedHealthDto Feed,
    string? NetworkVersion,
    DateOnly? NetworkServiceDate,
    DateOnly? GtfsFileDate);

/// <summary>Dev only: the schedule half of a board for a whole service day.</summary>
public sealed record TimetableDto(StopDto Stop, DateOnly Date, int Count, IReadOnlyList<TimetableRowDto> Departures);

public sealed record TimetableRowDto(
    string Time,
    DateTimeOffset Scheduled,
    string Line,
    OperatorDto Operator,
    string Destination,
    string TripId,
    DateOnly ServiceDate);
