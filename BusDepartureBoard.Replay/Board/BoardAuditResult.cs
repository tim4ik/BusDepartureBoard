using BusDepartureBoard.Domain;
using BusDepartureBoard.Engine;

namespace BusDepartureBoard.Replay.Board;

/// <summary>
/// One call of a trip on one stop's board at one tick. <paramref name="StopIndex"/> is the call's index in the trip's stops:
/// a route that serves the stop twice has two calls. <paramref name="Shown"/> is the time riders saw (see
/// <see cref="Departure.Shown"/>); null means the same as <paramref name="Expected"/>.
/// </summary>
internal sealed record BoardObservation(
    int Tick, DateTimeOffset At, string TripId, DateTimeOffset Scheduled, DateTimeOffset Expected, EtaSource Source,
    int? StopIndex = null, DateTimeOffset? Shown = null);

/// <summary>A stop passage the engine reported, and the tick that reported it (when the engine learned of it).</summary>
internal sealed record BoardPassage(
    string TripId, DateTimeOffset PassedAt, DateTimeOffset KnownAt, int KnownTick, int? StopIndex = null);

internal sealed class StopBoardRecord(string atco)
{
    public string Atco { get; } = atco;
    public List<BoardObservation> Observations { get; } = [];
    public List<BoardPassage> Passages { get; } = [];
}

internal sealed class BoardAuditResult
{
    public Dictionary<string, StopBoardRecord> Stops { get; } = new(StringComparer.Ordinal);
    public Dictionary<string, OperatorStats> ByOperator { get; } = new(StringComparer.Ordinal);
    public int Ticks { get; set; }
    public int UnreadableResponses { get; set; }
}

/// <summary>The numbers <c>board-audit</c> reports for one stop, from its record.</summary>
internal sealed record StopSummary(
    int Departures,
    int LiveDepartures,
    int InferredDepartures,
    double MaxJumpSeconds,
    int Jumps,
    int ExpectedBeforeTick,
    int LingeringObservations,
    double MaxLingerSeconds,
    int Passages,
    double? MedianAbsErrorSeconds,
    double? MedianAbsError5Seconds,
    double? MedianAbsError10Seconds,
    int InferredPassed,
    int EarlyMisses,
    double? MedianAbsShownErrorSeconds)
{
    /// <summary>A jump in expected time between two consecutive ticks over this is reported.</summary>
    public static readonly TimeSpan JumpLimit = TimeSpan.FromMinutes(2);

    /// <summary>An inferred departure the trip beat by more than this made a rider who trusted the board miss it.</summary>
    public static readonly TimeSpan EarlyMissLimit = TimeSpan.FromSeconds(60);

    public static StopSummary From(StopBoardRecord record)
    {
        var byTrip = record.Observations.GroupBy(o => o.TripId).ToDictionary(g => g.Key, g => g.OrderBy(o => o.Tick).ToList());

        double maxJump = 0;
        var jumps = 0;
        // Per call, not per trip: the two calls of a route serving the stop twice are minutes apart, not a jump.
        foreach (var observations in byTrip.Values.SelectMany(o => o.GroupBy(x => x.StopIndex).Select(g => g.ToList())))
        {
            for (var i = 1; i < observations.Count; i++)
            {
                var (before, after) = (observations[i - 1], observations[i]);
                if (before.Source != EtaSource.Live || after.Source != EtaSource.Live || after.Tick != before.Tick + 1)
                {
                    continue; // a match, a re-match or the switch from schedule to live is explained, not a jump
                }

                var jump = Math.Abs((after.Expected - before.Expected).TotalSeconds);
                maxJump = Math.Max(maxJump, jump);
                if (jump > JumpLimit.TotalSeconds)
                {
                    jumps++;
                }
            }
        }

        var lingering = 0;
        double maxLinger = 0;
        var errors = new List<double>();
        var errors5 = new List<double>();
        var errors10 = new List<double>();
        var shownErrors = new List<double>();
        int inferredPassed = 0, earlyMisses = 0;
        foreach (var passage in record.Passages)
        {
            if (!byTrip.TryGetValue(passage.TripId, out var ofTrip))
            {
                continue;
            }

            // Only the call that was passed: a later call at the same stop rightly stays on the board.
            var observations = ofTrip
                .Where(o => o.StopIndex is null || passage.StopIndex is null || o.StopIndex == passage.StopIndex)
                .ToList();

            lingering += observations.Count(o => o.Tick > passage.KnownTick); // the report tick itself may still show a bus standing within 30 m of the stop
            foreach (var o in observations.Where(o => o.At > passage.PassedAt))
            {
                maxLinger = Math.Max(maxLinger, (o.At - passage.PassedAt).TotalSeconds);
            }

            AddError(errors, observations, passage, TimeSpan.Zero);
            AddError(errors5, observations, passage, TimeSpan.FromMinutes(5));
            AddError(errors10, observations, passage, TimeSpan.FromMinutes(10));
            AddError(shownErrors, observations, passage, TimeSpan.Zero, shown: true);

            var inferred = observations.LastOrDefault(o => o.Source == EtaSource.Inferred && o.At <= passage.PassedAt);
            if (inferred is not null)
            {
                inferredPassed++;
                if (passage.PassedAt < inferred.Expected - EarlyMissLimit)
                {
                    earlyMisses++;
                }
            }
        }

        return new StopSummary(
            byTrip.Count,
            byTrip.Values.Count(o => o.Any(x => x.Source == EtaSource.Live)),
            byTrip.Values.Count(o => o.Any(x => x.Source == EtaSource.Inferred)),
            maxJump, jumps,
            record.Observations.Count(o => o.Source == EtaSource.Live && o.Expected < o.At),
            lingering, maxLinger, record.Passages.Count,
            AuditStats.Median(errors), AuditStats.Median(errors5), AuditStats.Median(errors10),
            inferredPassed, earlyMisses, AuditStats.Median(shownErrors));
    }

    /// <summary>
    /// The error of the last live ETA seen at least <paramref name="before"/> ahead of the passage: of the predicted time, or
    /// with <paramref name="shown"/> of the time riders saw.
    /// </summary>
    private static void AddError(
        List<double> into, List<BoardObservation> observations, BoardPassage passage, TimeSpan before, bool shown = false)
    {
        var last = observations.LastOrDefault(o => o.Source == EtaSource.Live && o.At <= passage.PassedAt - before);
        if (last is not null)
        {
            var time = shown ? last.Shown ?? last.Expected : last.Expected;
            into.Add(Math.Abs((time - passage.PassedAt).TotalSeconds));
        }
    }
}
