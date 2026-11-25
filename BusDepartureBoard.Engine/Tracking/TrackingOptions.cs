namespace BusDepartureBoard.Engine.Tracking;

/// <summary>
/// Thresholds of the matcher, the progress tracker and the vehicle lifecycle. Defaults are the architecture's starting
/// values; replay tunes them, so they bind from <c>BusEta:Tracking</c> instead of living in code.
/// </summary>
public sealed record TrackingOptions
{
    public const string Section = "BusEta:Tracking";

    /// <summary>How far behind the last distance a projection may land.</summary>
    public double WindowBehindMeters { get; init; } = 50;

    /// <summary>The forward window is <c>speed × Δt + base</c> beyond the last distance.</summary>
    public double WindowAheadSpeedMetersPerSecond { get; init; } = 25;

    public double WindowAheadBaseMeters { get; init; } = 100;

    /// <summary>A ping further than this from every segment in the window is off the route.</summary>
    public double OffRouteMeters { get; init; } = 75;

    public double BearingToleranceDegrees { get; init; } = 90;

    /// <summary>A projection up to this far behind the last distance is jitter: the distance stays put.</summary>
    public double BackwardJitterMeters { get; init; } = 30;

    /// <summary>Pings in a row that do not fit the pattern before the trip is dropped.</summary>
    public int OffRoutePingsToUnmatch { get; init; } = 5;

    /// <summary>The first projection after a match looks this far either side of the scheduled distance.</summary>
    public double SeedWindowMeters { get; init; } = 3_000;

    /// <summary>At match time the ping must lie this close to the trip's pattern.</summary>
    public double MatchPatternMeters { get; init; } = 150;

    /// <summary>How far either side of the aimed departure the matcher looks, nearest first, when the exact instant misses.</summary>
    public TimeSpan MatchTimeTolerance { get; init; } = TimeSpan.FromSeconds(60);

    /// <summary>Within this of the last stop the trip is over: the track stays matched at the end.</summary>
    public double EndOfTripMeters { get; init; } = 30;

    /// <summary>A passage is observed, not interpolated, when a ping lies this close to the stop.</summary>
    public double PassageObservedMeters { get; init; } = 30;

    public TimeSpan StaleAfter { get; init; } = TimeSpan.FromSeconds(120);
    public TimeSpan LostAfter { get; init; } = TimeSpan.FromSeconds(180);

    /// <summary>A ping older than this on arrival is dropped; it never creates or advances a track.</summary>
    public TimeSpan DropOnArrivalOlderThan { get; init; } = TimeSpan.FromSeconds(120);

    public TimeSpan FutureTolerance { get; init; } = TimeSpan.FromSeconds(60);

    /// <summary>Lost tracks are forgotten after this, which bounds memory.</summary>
    public TimeSpan LostEviction { get; init; } = TimeSpan.FromMinutes(30);
}
