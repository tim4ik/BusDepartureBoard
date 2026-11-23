namespace BusDepartureBoard.Domain;

public readonly record struct TripRef(string TripId, DateOnly ServiceDate);

/// <summary>See the vehicle lifecycle diagram in the architecture doc.</summary>
public enum TrackState { Unmatched, Matched, Stale, Lost, OffRoute }

/// <summary>Owned and mutated only by the engine.</summary>
public sealed class VehicleTrack
{
    public required VehicleId Vehicle { get; init; }
    public TrackState State { get; set; } = TrackState.Unmatched;
    public TripRef? Trip { get; set; }
    public VehiclePing? LastPing { get; set; }
    public double DistanceAlongPattern { get; set; }
    public int OffRoutePings { get; set; }
}

/// <summary>Predictor input. Delay is in seconds (positive = late), observed at ObservedAt (the ping's recorded-at).</summary>
public sealed record TripProgress(Trip Trip, double DistanceAlongRoute, DateTimeOffset ObservedAt, double DelaySeconds);

public enum EtaSource { Live, Schedule }

/// <summary>Predictor output. Uncertainty is empty in the MVP.</summary>
public sealed record StopEta(
    TripRef Trip,
    string StopAtcoCode,
    DateTimeOffset Scheduled,
    DateTimeOffset Expected,
    EtaSource Source,
    int? SecondsSinceLastPing,
    double? UncertaintySeconds);

/// <summary>History for priors and evaluation.</summary>
public sealed record StopPassage(
    TripRef Trip,
    VehicleId Vehicle,
    string StopAtcoCode,
    DateTimeOffset PassedAt,
    bool Interpolated);
