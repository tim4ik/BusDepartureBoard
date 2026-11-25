using BusDepartureBoard.Domain;
using BusDepartureBoard.Engine.Prediction;
using BusDepartureBoard.Engine.Tracking;

namespace BusDepartureBoard.Replay.Track;

/// <summary>
/// <c>track-audit</c>: feeds every archived response through the real parser and <c>Engine.Apply(batch, fetchedAt)</c>, so
/// it runs the same code as live, then reports per operator how well vehicles matched and tracked, and writes a Leaflet
/// page per chosen vehicle. It is the check that matching and tracking work before anything is built on them.
/// </summary>
internal static class TrackAudit
{
    private const int DefaultMapCount = 5;

    public static async Task<int> RunAsync(string[] args)
    {
        var options = TrackAuditArgs.Parse(args, out var error);
        if (options is null)
        {
            Console.Error.WriteLine(error);
            return 2;
        }

        var config = ScopeConfig.Load(options.ConfigPath);
        Console.WriteLine($"Loading {options.ZipPath} for {options.Date:yyyy-MM-dd} ...");
        var network = AuditInputs.LoadNetwork(options.ZipPath, options.Date, config);
        Console.WriteLine($"Network {network.Version}: {network.Trips.Count} trips.");

        var result = await ReplayAsync(
            AuditInputs.ReadDay(options.ArchiveDir, options.Date, config.Zone), network, config.Zone, config.Tracking,
            config.Prediction).ConfigureAwait(false);
        if (result.Responses == 0)
        {
            Console.Error.WriteLine("No archived responses found for that date.");
            return 1;
        }

        Console.WriteLine($"{result.Responses} responses replayed ({result.UnreadableResponses} unreadable).\n");
        TrackAuditReport.Write(Console.Out, result);

        var chosen = options.Vehicles.Count > 0 ? options.Vehicles : result.LongestTracks(DefaultMapCount);
        Directory.CreateDirectory(options.OutDir);
        foreach (var vehicle in chosen)
        {
            if (!result.Steps.TryGetValue(vehicle, out var steps))
            {
                Console.Error.WriteLine($"No matched track for {vehicle.Operator}:{vehicle.VehicleRef}; no map written.");
                continue;
            }

            var path = Path.Combine(options.OutDir, TrackAuditMap.FileName(vehicle));
            await File.WriteAllTextAsync(path, TrackAuditMap.Render(vehicle, steps)).ConfigureAwait(false);
            Console.WriteLine($"Map: {Path.GetFullPath(path)}");
        }

        return 0;
    }

    /// <summary>Replays responses in order with one engine. Unreadable responses are counted and skipped.</summary>
    internal static async Task<TrackAuditResult> ReplayAsync(
        IAsyncEnumerable<(DateTimeOffset FetchedAt, byte[] Body)> responses,
        Network network,
        TimeZoneInfo zone,
        TrackingOptions options,
        PredictionOptions? prediction = null) =>
        Replay(await AuditInputs.ParseAsync(responses).ConfigureAwait(false), network, zone, options, prediction);

    /// <summary>
    /// One engine over the batches in order; <c>now</c> is each batch's fetch time. A null batch is an unreadable response.
    /// <paramref name="prediction"/> null uses the starting thresholds (tests).
    /// </summary>
    internal static TrackAuditResult Replay(
        IEnumerable<PingBatch?> batches, Network network, TimeZoneInfo zone, TrackingOptions options,
        PredictionOptions? prediction = null)
    {
        var result = new TrackAuditResult();
        var engine = AuditInputs.CreateEngine(network, zone, options, prediction ?? new PredictionOptions());
        engine.StepObserver = step =>
        {
            if (!result.Steps.TryGetValue(step.Vehicle, out var list))
            {
                result.Steps[step.Vehicle] = list = [];
            }

            list.Add(new AuditStep(
                step.Vehicle, step.Ping.RecordedAt, step.Ping.Lat, step.Ping.Lon, step.Step.Kind,
                step.Step.DistanceAlongMeters, step.Step.RawAlongMeters, step.Step.OffsetMeters, step.Trip, step.Pattern));
        };

        foreach (var batch in batches)
        {
            if (batch is null)
            {
                result.UnreadableResponses++;
                continue;
            }

            result.Responses++;
            var tick = engine.Apply(batch, batch.FetchedAt);
            foreach (var (op, stats) in tick.Stats.ByOperator)
            {
                if (!result.ByOperator.TryGetValue(op, out var audit))
                {
                    result.ByOperator[op] = audit = new OperatorAudit();
                }

                audit.Totals.Add(stats);
                audit.KeyedVehicleTicks += stats.KeyedVehicles;
                audit.MatchedVehicleTicks += stats.MatchedVehicles;
            }
        }

        Summarise(result, options.LostAfter);
        return result;
    }

    private static void Summarise(TrackAuditResult result, TimeSpan lostAfter)
    {
        foreach (var (vehicle, steps) in result.Steps)
        {
            if (!result.ByOperator.TryGetValue(vehicle.Operator, out var audit))
            {
                continue; // cannot happen: every stepped vehicle was in some tick's stats
            }

            audit.Vehicles++;
            audit.VehicleHours += TrackedHours(steps, lostAfter);
            foreach (var step in steps)
            {
                if (!double.IsNaN(step.OffsetMeters))
                {
                    audit.Offsets.Add(step.OffsetMeters);
                }

                switch (step.Kind)
                {
                    case ProgressKind.Seeded:
                        continue;
                    case ProgressKind.BackwardIgnored:
                        audit.BackwardJumps++;
                        break;
                    case ProgressKind.OffRoute:
                        audit.OffRoutePings++;
                        break;
                }

                audit.TrackedPings++;
            }
        }
    }

    /// <summary>
    /// Time spent on a matched trip: the gaps between steps within one run. A seed starts a new run, so the time before it
    /// (unmatched, lost, between trips) does not count, and nor does a gap long enough for the track to have been lost.
    /// </summary>
    internal static double TrackedHours(IReadOnlyList<AuditStep> steps, TimeSpan lostAfter)
    {
        var total = TimeSpan.Zero;
        for (var i = 1; i < steps.Count; i++)
        {
            var gap = steps[i].At - steps[i - 1].At;
            if (steps[i].Kind != ProgressKind.Seeded && gap <= lostAfter)
            {
                total += gap;
            }
        }

        return total.TotalHours;
    }
}
