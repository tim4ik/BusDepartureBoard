using System.Globalization;
using BusDepartureBoard.Domain;

namespace BusDepartureBoard.Replay.Track;

/// <summary>Prints the per-operator numbers of a <see cref="TrackAuditResult"/>.</summary>
internal static class TrackAuditReport
{
    public static void Write(TextWriter output, TrackAuditResult result)
    {
        foreach (var (op, audit) in result.ByOperator.OrderBy(kv => kv.Key, StringComparer.Ordinal))
        {
            var t = audit.Totals;
            output.WriteLine(op);
            output.WriteLine($"  match rate            {Pct(audit.MatchRate)}  ({audit.MatchedVehicleTicks} matched / {audit.KeyedVehicleTicks} keyed vehicle-ticks)");
            output.WriteLine("  match attempts        " + string.Join(", ",
                Enum.GetValues<MatchOutcome>().Select(o => $"{o} {t.Outcome(o)}")));
            output.WriteLine($"  pings                 fresh {t.FreshPings}, repeats {t.RepeatsDropped}, stale on arrival {t.StaleOnArrivalDropped}, future {t.FutureDropped}");
            output.WriteLine($"  backward jumps >30 m  {Num(audit.BackwardJumpsPer100)} per 100 tracked pings ({audit.BackwardJumps} of {audit.TrackedPings})");
            output.WriteLine($"  off-route             {Pct(audit.OffRouteRate)} of tracked pings ({audit.OffRoutePings}); unmatches {t.Unmatches} = {Num(audit.UnmatchesPerVehicleHour)} per vehicle-hour ({audit.Vehicles} vehicles, {Num(audit.VehicleHours)} h)");
            output.WriteLine($"  offset from pattern   median {Num(audit.OffsetPercentile(0.5))} m, p90 {Num(audit.OffsetPercentile(0.9))} m");
            output.WriteLine($"  passages              {t.Passages}");
            output.WriteLine();
        }
    }

    internal static string Pct(double? ratio) =>
        ratio is { } r ? (r * 100).ToString("0.0", CultureInfo.InvariantCulture) + "%" : "-";

    internal static string Num(double? value) =>
        value is { } v ? v.ToString("0.0", CultureInfo.InvariantCulture) : "-";
}
