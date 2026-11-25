using BusDepartureBoard.Bods.Gtfs;
using BusDepartureBoard.Bods.Siri;
using BusDepartureBoard.Domain;
using BusDepartureBoard.Storage;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace BusDepartureBoard.Replay.Join;

/// <summary>
/// <c>join-audit</c>: runs archived SIRI-VM pings against the GTFS network and reports, per operator, how the Block 4
/// matcher key (operator, line, origin stop, origin aimed departure) joins to trips, how SIRI direction pairs with GTFS
/// <c>direction_id</c>, and whether the journey refs equal <c>vehicle_journey_code</c>. It is the go/no-go for Block 4.
/// </summary>
internal static class JoinAudit
{
    public static async Task<int> RunAsync(string[] args)
    {
        var options = JoinAuditArgs.Parse(args, out var error);
        if (options is null)
        {
            Console.Error.WriteLine(error);
            return 2;
        }

        var (scope, zone, _) = ScopeConfig.Load(options.ConfigPath);
        var pings = await ReadPingsAsync(options.Source, options.Date, zone).ConfigureAwait(false);
        if (pings.Count == 0)
        {
            Console.Error.WriteLine("No pings found.");
            return 1;
        }

        // The service date is the (local) date of the pings, unless one is given.
        var serviceDate = options.Date ?? ServiceTime.LocalDate(pings.Min(p => p.RecordedAt), zone);
        Console.WriteLine($"Loading {options.ZipPath} for {serviceDate:yyyy-MM-dd} ...");
        var network = GtfsNetworkLoader.Load(options.ZipPath, serviceDate, scope, zone, NullLogger.Instance);
        Console.WriteLine($"Network {network.Version}: {network.Trips.Count} trips; {pings.Count} unique pings.\n");

        JoinAuditReport.Write(Console.Out, Tally(pings, network));
        return 0;
    }

    /// <summary>One <see cref="JoinTally"/> per operator seen in <paramref name="pings"/>.</summary>
    internal static Dictionary<string, JoinTally> Tally(IEnumerable<VehiclePing> pings, Network network)
    {
        var linesByOperator = network.Trips.Values.Select(t => (t.Operator, t.Line)).ToHashSet();
        var tallies = new Dictionary<string, JoinTally>(StringComparer.Ordinal);
        foreach (var ping in pings)
        {
            if (!tallies.TryGetValue(ping.Vehicle.Operator, out var tally))
            {
                tallies[ping.Vehicle.Operator] = tally = new JoinTally();
            }

            tally.Observe(ping, network, linesByOperator);
        }

        return tallies;
    }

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
        var (from, to) = ServiceTime.ClockDay(day, zone);
        await foreach (var (_, body) in archive.ReadAsync(from, to))
        {
            using var stream = new MemoryStream(body, writable: false);
            Add(stream);
        }

        return pings;
    }
}
