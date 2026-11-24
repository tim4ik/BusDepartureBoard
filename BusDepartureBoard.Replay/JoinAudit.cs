using System.Globalization;
using BusDepartureBoard.Bods;
using BusDepartureBoard.Bods.Gtfs;
using BusDepartureBoard.Domain;
using BusDepartureBoard.Storage;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace BusDepartureBoard.Replay;

/// <summary>
/// <c>join-audit</c>: runs archived SIRI-VM pings against the GTFS network and reports, per operator, how the Block 4
/// matcher key (operator, line, origin stop, origin aimed departure) joins to trips, how SIRI direction pairs with GTFS
/// <c>direction_id</c>, and whether the journey refs equal <c>vehicle_journey_code</c>. It is the go/no-go for Block 4.
/// </summary>
internal static class JoinAudit
{
    private sealed class Tally
    {
        public int Pings, Keyed, One, Zero, Several, ZeroUnknownOrigin, ZeroUnknownLine, ZeroTimeMismatch, OriginKnown, OriginSeen;
        public int JourneyRefSeen, JourneyRefEqualsCode, BlockRefSeen, BlockRefEqualsBlockId;
        public int DatedRefEqualsCode;
        public Dictionary<(string Siri, string Gtfs), int> Directions { get; } = [];
    }

    public static async Task<int> RunAsync(string[] args)
    {
        // join-audit <archiveDir | file.xml> <gtfs.zip> [--date yyyy-MM-dd]
        if (args.Length < 2)
        {
            Console.Error.WriteLine("Usage: join-audit <archiveDir | response.xml> <gtfs.zip> [--date yyyy-MM-dd]");
            return 2;
        }

        var source = args[0];
        var zipPath = args[1];
        DateOnly? date = null;
        for (var i = 2; i < args.Length - 1; i++)
        {
            if (args[i] == "--date")
            {
                date = DateOnly.ParseExact(args[i + 1], "yyyy-MM-dd", CultureInfo.InvariantCulture);
            }
        }

        var zone = TimeZoneInfo.FindSystemTimeZoneById("Europe/London");
        var pings = await ReadPingsAsync(source, date, zone).ConfigureAwait(false);
        if (pings.Count == 0)
        {
            Console.Error.WriteLine("No pings found.");
            return 1;
        }

        // The service date is the (local) date of the pings, unless one is given.
        var serviceDate = date ?? DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(pings.Min(p => p.RecordedAt), zone).DateTime);
        var scope = new ScopeOptions
        {
            BoundingBox = new BoundingBox { MinLat = 53.90, MaxLat = 54.02, MinLon = -1.20, MaxLon = -0.98 },
        };
        Console.WriteLine($"Loading {zipPath} for {serviceDate:yyyy-MM-dd} ...");
        var network = GtfsNetworkLoader.Load(zipPath, serviceDate, scope, zone, NullLogger.Instance);
        Console.WriteLine($"Network {network.Version}: {network.Trips.Count} trips; {pings.Count} unique pings.\n");

        var linesByOperator = network.Trips.Values.Select(t => (t.Operator, t.Line)).ToHashSet();
        var tallies = new SortedDictionary<string, Tally>(StringComparer.Ordinal);

        foreach (var p in pings)
        {
            if (!tallies.TryGetValue(p.Vehicle.Operator, out var t))
            {
                tallies[p.Vehicle.Operator] = t = new Tally();
            }

            t.Pings++;
            if (p.OriginStop is not null)
            {
                t.OriginSeen++;
                if (network.Stops.ContainsKey(p.OriginStop))
                {
                    t.OriginKnown++;
                }
            }

            if (p.JourneyRef is not null)
            {
                t.JourneyRefSeen++;
            }

            if (p.BlockRef is not null)
            {
                t.BlockRefSeen++;
            }

            if (p.Line is null || p.OriginStop is null || p.OriginAimedDeparture is null)
            {
                continue;
            }

            t.Keyed++;
            var key = new OriginKey(p.Vehicle.Operator, p.Line, p.OriginStop, p.OriginAimedDeparture.Value.ToUniversalTime());
            network.TripsByOrigin.TryGetValue(key, out var refs);
            switch (refs?.Count ?? 0)
            {
                case 0:
                    t.Zero++;
                    if (!network.Stops.ContainsKey(p.OriginStop))
                    {
                        t.ZeroUnknownOrigin++;
                    }
                    else if (!linesByOperator.Contains((p.Vehicle.Operator, p.Line)))
                    {
                        t.ZeroUnknownLine++;
                    }
                    else
                    {
                        t.ZeroTimeMismatch++;
                    }

                    continue;
                case 1:
                    t.One++;
                    break;
                default:
                    t.Several++;
                    break;
            }

            var trips = refs!.Select(r => network.Trips[r]).ToList();
            if (refs!.Count == 1 && p.Direction is not null && trips[0].Direction is not null)
            {
                var pair = (p.Direction, trips[0].Direction!);
                t.Directions[pair] = t.Directions.GetValueOrDefault(pair) + 1;
            }

            if (p.JourneyRef is not null && trips.Any(x => x.VehicleJourneyCode == p.JourneyRef))
            {
                t.JourneyRefEqualsCode++;
            }

            if (p.BlockRef is not null && trips.Any(x => x.BlockId == p.BlockRef))
            {
                t.BlockRefEqualsBlockId++;
            }
        }

        Console.WriteLine("Operator   pings  keyed   one   zero  several | zero: origin?  line?  time? | origin in GTFS | journeyRef=vjc  blockRef=block_id");
        foreach (var (op, t) in tallies)
        {
            Console.WriteLine(
                $"{op,-9} {t.Pings,6} {t.Keyed,6} {Pct(t.One, t.Keyed),5} {Pct(t.Zero, t.Keyed),6} {Pct(t.Several, t.Keyed),7} | " +
                $"{t.ZeroUnknownOrigin,12} {t.ZeroUnknownLine,6} {t.ZeroTimeMismatch,6} | {Pct(t.OriginKnown, t.OriginSeen),14} | " +
                $"{Pct(t.JourneyRefEqualsCode, t.JourneyRefSeen),14}  {Pct(t.BlockRefEqualsBlockId, t.BlockRefSeen),16}");
        }

        Console.WriteLine("\nDirection pairing (SIRI DirectionRef -> GTFS direction_id), single-trip joins only:");
        foreach (var (op, t) in tallies.Where(kv => kv.Value.Directions.Count > 0))
        {
            Console.WriteLine($"  {op}: " + string.Join(", ",
                t.Directions.OrderBy(kv => kv.Key).Select(kv => $"{kv.Key.Siri}->{kv.Key.Gtfs} x{kv.Value}")));
        }

        return 0;
    }

    private static string Pct(int part, int whole) =>
        whole == 0 ? "-" : (100.0 * part / whole).ToString("0.0", CultureInfo.InvariantCulture) + "%";

    /// <summary>Unique pings (an archive repeats stale vehicles): one per (operator, vehicle, recorded-at).</summary>
    private static async Task<List<VehiclePing>> ReadPingsAsync(string source, DateOnly? date, TimeZoneInfo zone)
    {
        var seen = new HashSet<(VehicleId, DateTimeOffset)>();
        var pings = new List<VehiclePing>();

        void Add(Stream xml)
        {
            foreach (var p in SiriVmParser.Parse(xml).Pings)
            {
                if (seen.Add((p.Vehicle, p.RecordedAt)))
                {
                    pings.Add(p);
                }
            }
        }

        if (File.Exists(source))
        {
            await using var file = File.OpenRead(source);
            Add(file);
            return pings;
        }

        if (date is not { } day)
        {
            throw new ArgumentException("--date is required when the source is an archive directory.");
        }

        var archive = new GzipRawArchive(Options.Create(new ArchiveOptions { Directory = source }));
        var from = new ServiceTime(day, 0).ToUtc(zone);
        var to = new ServiceTime(day.AddDays(1), 0).ToUtc(zone);
        await foreach (var (_, body) in archive.ReadAsync(from, to))
        {
            using var stream = new MemoryStream(body, writable: false);
            Add(stream);
        }

        return pings;
    }
}
