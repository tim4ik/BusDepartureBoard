using System.Globalization;

namespace BusDepartureBoard.Replay.Join;

/// <summary>Prints the per-operator join tables.</summary>
internal static class JoinAuditReport
{
    public static void Write(TextWriter output, IReadOnlyDictionary<string, JoinTally> tallies)
    {
        output.WriteLine("Operator   pings  keyed   one   zero  several | zero: origin?  line?  time? | origin in GTFS | journeyRef=vjc  blockRef=block_id");
        foreach (var (op, t) in tallies.OrderBy(kv => kv.Key, StringComparer.Ordinal))
        {
            output.WriteLine(
                $"{op,-9} {t.Pings,6} {t.Keyed,6} {Pct(t.One, t.Keyed),5} {Pct(t.Zero, t.Keyed),6} {Pct(t.Several, t.Keyed),7} | " +
                $"{t.ZeroUnknownOrigin,12} {t.ZeroUnknownLine,6} {t.ZeroTimeMismatch,6} | {Pct(t.OriginKnown, t.OriginSeen),14} | " +
                $"{Pct(t.JourneyRefEqualsCode, t.JourneyRefSeen),14}  {Pct(t.BlockRefEqualsBlockId, t.BlockRefSeen),16}");
        }

        output.WriteLine("\nDirection pairing (SIRI DirectionRef -> GTFS direction), single-trip joins only:");
        foreach (var (op, t) in tallies.Where(kv => kv.Value.Directions.Count > 0).OrderBy(kv => kv.Key, StringComparer.Ordinal))
        {
            output.WriteLine($"  {op}: " + string.Join(", ",
                t.Directions.OrderBy(kv => kv.Key).Select(kv => $"{kv.Key.Siri}->{kv.Key.Gtfs} x{kv.Value}")));
        }
    }

    internal static string Pct(int part, int whole) =>
        whole == 0 ? "-" : (100.0 * part / whole).ToString("0.0", CultureInfo.InvariantCulture) + "%";
}
