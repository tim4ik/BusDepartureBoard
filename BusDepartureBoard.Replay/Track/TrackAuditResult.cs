using BusDepartureBoard.Domain;
using BusDepartureBoard.Engine;
using BusDepartureBoard.Engine.Tracking;

namespace BusDepartureBoard.Replay.Track;

/// <summary>One tracker decision, kept for the audit: where the ping was, where it projected and how far off the pattern it was.</summary>
internal sealed record AuditStep(
    VehicleId Vehicle,
    DateTimeOffset At,
    double Lat,
    double Lon,
    ProgressKind Kind,
    double DistanceAlongMeters,
    double RawAlongMeters,
    double OffsetMeters,
    TripRef Trip,
    Pattern Pattern);

/// <summary>What a replay over an archive found for one operator.</summary>
internal sealed class OperatorAudit
{
    /// <summary>Counters over the whole replay: outcomes, drops, off-route pings, unmatches, passages.</summary>
    public OperatorStats Totals { get; } = new();

    /// <summary>Vehicle counts summed over ticks: matched vehicle-ticks over keyed vehicle-ticks is the match rate.</summary>
    public long KeyedVehicleTicks { get; set; }

    public long MatchedVehicleTicks { get; set; }

    /// <summary>Steps after the seed: every ping the tracker projected on a held trip.</summary>
    public int TrackedPings { get; set; }

    public int BackwardJumps { get; set; }
    public int OffRoutePings { get; set; }

    /// <summary>Distinct vehicles with at least one step, and the time they spent on a matched trip.</summary>
    public int Vehicles { get; set; }

    public double VehicleHours { get; set; }

    /// <summary>Offsets from the pattern, in metres, of every ping that projected.</summary>
    public List<double> Offsets { get; } = [];

    public double? MatchRate => KeyedVehicleTicks == 0 ? null : (double)MatchedVehicleTicks / KeyedVehicleTicks;
    public double? BackwardJumpsPer100 => TrackedPings == 0 ? null : 100.0 * BackwardJumps / TrackedPings;
    public double? OffRouteRate => TrackedPings == 0 ? null : (double)OffRoutePings / TrackedPings;
    public double? UnmatchesPerVehicleHour => VehicleHours <= 0 ? null : Totals.Unmatches / VehicleHours;

    public double? OffsetPercentile(double p)
    {
        if (Offsets.Count == 0)
        {
            return null;
        }

        var sorted = Offsets.Order().ToList();
        // Nearest rank: the smallest value with at least p of the sample at or below it.
        return sorted[Math.Clamp((int)Math.Ceiling(p * sorted.Count) - 1, 0, sorted.Count - 1)];
    }
}

internal sealed class TrackAuditResult
{
    public Dictionary<string, OperatorAudit> ByOperator { get; } = new(StringComparer.Ordinal);

    /// <summary>Every step, per vehicle, in time order.</summary>
    public Dictionary<VehicleId, List<AuditStep>> Steps { get; } = [];

    public int Responses { get; set; }
    public int UnreadableResponses { get; set; }

    /// <summary>The vehicles followed longest on a matched trip, longest first.</summary>
    public IReadOnlyList<VehicleId> LongestTracks(int count) =>
        Steps.Where(kv => kv.Value.Count > 0)
            .OrderByDescending(kv => kv.Value.Count(s => s.Kind is not ProgressKind.Seeded))
            .ThenBy(kv => kv.Key.Operator, StringComparer.Ordinal)
            .ThenBy(kv => kv.Key.VehicleRef, StringComparer.Ordinal)
            .Take(count)
            .Select(kv => kv.Key)
            .ToList();
}
