namespace BusDepartureBoard.Domain;

public readonly record struct TripRef(string TripId, DateOnly ServiceDate);

/// <summary>See the vehicle lifecycle diagram in the architecture doc.</summary>
public enum TrackState { Unmatched, Matched, Stale, Lost, OffRoute }

/// <summary>Why a match attempt ended as it did. <see cref="TripTaken"/> is the engine's: the matcher knows nothing of other vehicles.</summary>
public enum MatchOutcome { Matched, MatchedByLineTime, NoKey, NoTrip, Ambiguous, OffPattern, TripTaken }

/// <summary>A matcher's answer: the trip, when one was found, and the reason either way.</summary>
public readonly record struct MatchResult(TripRef? Trip, MatchOutcome Outcome);

/// <summary>
/// What a ping says about the trip it is running: line, origin stop and the origin's aimed departure. A bus keeps its key
/// for the whole trip, so a changed key means a new trip. <paramref name="OriginStop"/> is null when the feed gave none.
/// </summary>
public readonly record struct MatchKey(string Line, string? OriginStop, DateTimeOffset AimedDeparture)
{
    /// <summary>Null when the ping has no line or no aimed departure.</summary>
    public static MatchKey? From(VehiclePing ping) =>
        ping.Line is { } line && ping.OriginAimedDeparture is { } aimed
            ? new MatchKey(line, ping.OriginStop, aimed.ToUniversalTime())
            : null;

    /// <summary>
    /// Whether both keys name the same trip. The origin only counts when both carry one: feeds leave it out now and then,
    /// and a ping that does is still on the same trip.
    /// </summary>
    public bool SameTrip(MatchKey other) =>
        Line == other.Line
        && AimedDeparture == other.AimedDeparture
        && (OriginStop is null || other.OriginStop is null || OriginStop == other.OriginStop);
}

/// <summary>
/// The trip a track last let go of and how far along its pattern it had got. <paramref name="OffRoute"/> is true when it
/// was dropped for not fitting the pattern.
/// </summary>
public sealed record ReleasedTrip(TripRef Trip, string PatternId, double DistanceAlongPattern, bool OffRoute);

/// <summary>Owned and mutated only by the engine.</summary>
public sealed class VehicleTrack
{
    public required VehicleId Vehicle { get; init; }
    public TrackState State { get; set; } = TrackState.Unmatched;
    public TripRef? Trip { get; set; }
    public string? PatternId { get; set; }
    public VehiclePing? LastPing { get; set; }

    /// <summary>Distance along the trip's pattern. Never decreases while the trip is held.</summary>
    public double DistanceAlongPattern { get; set; }

    /// <summary>Recorded-at of the last ping that fixed <see cref="DistanceAlongPattern"/>; the base for the next window and passage times.</summary>
    public DateTimeOffset? LastProjectedAt { get; set; }

    /// <summary>The key the current trip was matched on; a ping with a different key triggers a re-match.</summary>
    public MatchKey? MatchedKey { get; set; }

    /// <summary>Pings in a row that did not fit the pattern; reset by any ping that does.</summary>
    public int ConsecutiveOffRoute { get; set; }

    /// <summary>
    /// The trip this vehicle last let go of, kept while it is unmatched. A re-match onto the same trip resumes from where
    /// it got to, so the stops it already passed are not passed again.
    /// </summary>
    public ReleasedTrip? Released { get; set; }

    /// <summary>
    /// How far the current trip actually advanced: 0 for a trip only seeded, so a seed never sets the resume floor
    /// (see <see cref="Released"/>). A resumed trip starts from the distance it was released at.
    /// </summary>
    public double AdvancedMeters { get; set; }

    /// <summary>
    /// The last prediction found the current trip's delay too big to believe: likely a wrong match, so the trip shows
    /// schedule-only and the track's progress does not take stops off its board.
    /// </summary>
    public bool DelayImplausible { get; set; }

    /// <summary>
    /// Set when the bus first comes within reach of its trip's last stop, kept while it waits there (also after its key
    /// switches to the next trip) and cleared when it drives off. Null away from a terminus.
    /// </summary>
    public TerminusArrival? TerminusArrival { get; set; }
}

/// <summary>The trip just finished, its last stop and the recorded-at time of the ping that first reached it.</summary>
public sealed record TerminusArrival(TripRef Trip, string StopAtcoCode, DateTimeOffset At);

/// <summary>
/// Predictor input. Delay is in seconds (positive = late), observed at ObservedAt (the ping's recorded-at), and computed by
/// the engine. <paramref name="ReadyAt"/> is the earliest time a bus standing at its origin can leave.
/// </summary>
public sealed record TripProgress(
    Trip Trip,
    double DistanceAlongRoute,
    DateTimeOffset ObservedAt,
    double DelaySeconds,
    int? SecondsSinceLastPing = null,
    DateTimeOffset? ReadyAt = null);

/// <summary>
/// Where a departure's time comes from. <see cref="Inferred"/>: from the bus expected to run the trip next, not from a
/// bus running it.
/// </summary>
public enum EtaSource { Live, Schedule, Inferred }

/// <summary>Predictor output. Uncertainty is empty in the MVP.</summary>
public sealed record StopEta(
    TripRef Trip,
    string StopAtcoCode,
    int StopIndex,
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
    bool Interpolated,
    int? StopIndex = null);
