using System.Globalization;
using BusDepartureBoard.Bods.Gtfs;
using BusDepartureBoard.Domain;
using BusDepartureBoard.Engine.Tracking;
using BusDepartureBoard.Replay.Track;
using BusDepartureBoard.Storage;
using Microsoft.Extensions.Logging.Abstractions;

namespace BusDepartureBoard.Replay.Block;

/// <summary>When a vehicle's key changed from trip A to trip K, relative to A's last stop.</summary>
internal enum SwitchTiming { BeforeArrival, WhileWaiting, AfterDeparture }

/// <summary>One key change of one vehicle.</summary>
internal sealed record BlockSwitch(
    VehicleId Vehicle, TripRef From, TripRef To, SwitchTiming Timing, bool IsNextInBlock, bool SameTerminus, TimeSpan? Turnaround);

internal sealed class BlockAuditResult
{
    public List<BlockSwitch> Switches { get; } = [];

    /// <summary>Per operator: trips that reached their last stop and were never followed by a new key.</summary>
    public Dictionary<string, int> EndedWithoutKey { get; } = new(StringComparer.Ordinal);

    public int Responses { get; set; }
}

/// <summary>
/// <c>block-audit</c>: measures what next-trip inference rests on. For every vehicle whose key changes from trip A to trip K it
/// records when the switch happened relative to A's last stop (before the bus arrived, while it waited, after it moved
/// off), whether K is the next trip in A's GTFS block, and the turnaround: arriving at A's last stop to leaving K's origin.
/// The 10th percentile per operator sets the minimum layover; an operator whose switches match the block in under 90% of
/// cases gets <c>InferNextTripOperators</c> switched off.
/// </summary>
internal static class BlockAudit
{
    /// <summary>A bus within this of its last stop is at the terminus (the same distance the engine uses).</summary>
    private const double TerminusMeters = 300;

    public static async Task<int> RunAsync(string[] args)
    {
        var options = TrackAuditArgs.Parse(args, out var error);
        if (options is null)
        {
            Console.Error.WriteLine(error);
            return 2;
        }

        var (scope, zone, tracking) = ScopeConfig.Load(options.ConfigPath);
        Console.WriteLine($"Loading {options.ZipPath} for {options.Date:yyyy-MM-dd} ...");
        var network = GtfsNetworkLoader.Load(options.ZipPath, options.Date, scope, zone, NullLogger.Instance);
        var archive = new GzipRawArchive(Microsoft.Extensions.Options.Options.Create(new ArchiveOptions { Directory = options.ArchiveDir }));
        var (from, to) = ServiceTime.ClockDay(options.Date, zone);
        var track = await TrackAudit.ReplayAsync(archive.ReadAsync(from, to), network, zone, tracking).ConfigureAwait(false);
        if (track.Responses == 0)
        {
            Console.Error.WriteLine("No archived responses found for that date.");
            return 1;
        }

        var result = Analyse(track, network, tracking);
        Console.WriteLine($"{track.Responses} responses replayed.\n");
        Write(Console.Out, result);
        return 0;
    }

    internal static BlockAuditResult Analyse(TrackAuditResult track, Network network, TrackingOptions tracking)
    {
        var result = new BlockAuditResult { Responses = track.Responses };
        foreach (var (vehicle, steps) in track.Steps)
        {
            for (var i = 1; i < steps.Count; i++)
            {
                if (steps[i].Trip == steps[i - 1].Trip)
                {
                    continue;
                }

                var runStart = i - 1;
                while (runStart > 0 && steps[runStart - 1].Trip == steps[i - 1].Trip)
                {
                    runStart--;
                }

                result.Switches.Add(Classify(vehicle, steps, runStart, i, network, tracking));
            }

            // A run that ended at its last stop and was the vehicle's last: no new key before it drove away or went quiet.
            var last = steps[^1];
            if (AtLastStop(last, tracking))
            {
                result.EndedWithoutKey[vehicle.Operator] = result.EndedWithoutKey.GetValueOrDefault(vehicle.Operator) + 1;
            }
        }

        return result;
    }

    private static BlockSwitch Classify(
        VehicleId vehicle, List<AuditStep> steps, int runStart, int switchAt, Network network, TrackingOptions tracking)
    {
        var before = steps[switchAt - 1];
        var after = steps[switchAt];
        var (endLat, endLon) = LastStopPoint(before.Pattern);

        var timing = !AtLastStop(before, tracking) ? SwitchTiming.BeforeArrival
            : Polylines.DistanceMeters(after.Lat, after.Lon, endLat, endLon) <= TerminusMeters ? SwitchTiming.WhileWaiting
            : SwitchTiming.AfterDeparture;

        var (originLat, originLon) = Polylines.PointAt(after.Pattern.Polyline, after.Pattern.Cumulative, 0);
        var sameTerminus = Polylines.DistanceMeters(originLat, originLon, endLat, endLon) <= TerminusMeters;

        // The turnaround runs from the first ping at the last stop to the first one past 30 m along the new trip.
        TimeSpan? turnaround = null;
        var arrived = steps.Skip(runStart).Take(switchAt - runStart).FirstOrDefault(s => AtLastStop(s, tracking));
        var left = steps.Skip(switchAt).TakeWhile(s => s.Trip == after.Trip).FirstOrDefault(s => s.DistanceAlongMeters > 30);
        if (arrived is not null && left is not null)
        {
            turnaround = left.At - arrived.At;
        }

        return new BlockSwitch(
            vehicle, before.Trip, after.Trip, timing, network.NextInBlock.TryGetValue(before.Trip, out var next) && next == after.Trip,
            sameTerminus, turnaround);
    }

    private static bool AtLastStop(AuditStep step, TrackingOptions tracking) =>
        step.DistanceAlongMeters >= step.Pattern.StopDistances[^1] - tracking.EndOfTripMeters;

    private static (double Lat, double Lon) LastStopPoint(Pattern pattern) =>
        Polylines.PointAt(pattern.Polyline, pattern.Cumulative, pattern.StopDistances[^1]);

    internal static void Write(TextWriter output, BlockAuditResult result)
    {
        foreach (var group in result.Switches.GroupBy(s => s.Vehicle.Operator).OrderBy(g => g.Key, StringComparer.Ordinal))
        {
            var switches = group.ToList();
            var next = switches.Count(s => s.IsNextInBlock);
            var turnarounds = switches.Where(s => s.Turnaround is not null && s.Timing == SwitchTiming.WhileWaiting)
                .Select(s => s.Turnaround!.Value.TotalSeconds).Order().ToList();
            output.WriteLine(group.Key);
            output.WriteLine($"  key switches          {switches.Count}");
            output.WriteLine("  when                  " + string.Join(", ",
                Enum.GetValues<SwitchTiming>().Select(t => $"{t} {switches.Count(s => s.Timing == t)}")));
            output.WriteLine($"  next trip in block    {Pct(next, switches.Count)} ({next} of {switches.Count})"
                + (switches.Count >= 10 && next < 0.9 * switches.Count ? "  -> switch inference off for this operator" : ""));
            output.WriteLine($"  not the block's next  same terminus {switches.Count(s => !s.IsNextInBlock && s.SameTerminus)}, elsewhere {switches.Count(s => !s.IsNextInBlock && !s.SameTerminus)}");
            output.WriteLine($"  ended with no new key {result.EndedWithoutKey.GetValueOrDefault(group.Key)}");
            output.WriteLine($"  turnaround (waiting)  p10 {Seconds(Percentile(turnarounds, 0.1))}, median {Seconds(Percentile(turnarounds, 0.5))} ({turnarounds.Count} switches)");
            output.WriteLine();
        }

        if (result.Switches.Count == 0)
        {
            output.WriteLine("No key switches found.");
        }
    }

    /// <summary>Nearest rank over a sorted sample.</summary>
    internal static double? Percentile(List<double> sorted, double p) =>
        sorted.Count == 0 ? null : sorted[Math.Clamp((int)Math.Ceiling(p * sorted.Count) - 1, 0, sorted.Count - 1)];

    private static string Pct(int part, int whole) =>
        whole == 0 ? "-" : (100.0 * part / whole).ToString("0.0", CultureInfo.InvariantCulture) + "%";

    private static string Seconds(double? value) =>
        value is { } v ? v.ToString("0", CultureInfo.InvariantCulture) + " s" : "-";
}
