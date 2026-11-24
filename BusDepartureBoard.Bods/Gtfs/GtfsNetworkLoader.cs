using System.Diagnostics;
using System.IO.Compression;
using System.Security.Cryptography;
using BusDepartureBoard.Domain;
using Microsoft.Extensions.Logging;

namespace BusDepartureBoard.Bods.Gtfs;

/// <summary>
/// Builds a <see cref="Network"/> from a GTFS zip on disk. Synchronous and CPU-bound (about 1.5 GB of CSV for the
/// Yorkshire file), so callers run it off the request path. The Replay audit calls it directly.
/// </summary>
public static class GtfsNetworkLoader
{
    /// <summary>The zip is flagged when its export date is more than this many days before the service date.</summary>
    internal const int StaleAfterDays = 3;

    /// <summary>Flag the feed when more than this share of in-scope services end within a week.</summary>
    internal const double EndingSoonWarnFraction = 0.25;

    public static Network Load(
        string zipPath,
        DateOnly serviceDate,
        ScopeOptions scope,
        TimeZoneInfo zone,
        ILogger log,
        CancellationToken ct = default)
    {
        var clock = Stopwatch.StartNew();
        var version = BuildVersionSuffix(zipPath);

        using var zip = ZipFile.OpenRead(zipPath);
        var window = new[] { serviceDate.AddDays(-1), serviceDate, serviceDate.AddDays(1) };
        var feed = GtfsReader.Read(zip, serviceDate, window, scope.BoundingBox, ParseOperators(scope.Operators), ct);

        var fileStem = Path.GetFileNameWithoutExtension(zipPath);
        var network = NetworkBuilder.Build(feed, serviceDate, zone,
            $"{fileStem}-{(feed.FileDate ?? serviceDate):yyyyMMdd}-{version}");
        clock.Stop();

        Report(network, feed.Stats, clock.Elapsed, log);
        return network;
    }

    /// <summary>Null for "all operators"; otherwise the NOCs from <c>BusEta:Scope:Operators</c>.</summary>
    internal static HashSet<string>? ParseOperators(string? operators)
    {
        var text = operators?.Trim();
        if (string.IsNullOrEmpty(text) || text == "*")
        {
            return null;
        }

        return text.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .ToHashSet(StringComparer.Ordinal);
    }

    private static string BuildVersionSuffix(string zipPath)
    {
        using var stream = File.OpenRead(zipPath);
        return Convert.ToHexString(SHA256.HashData(stream))[..8].ToLowerInvariant();
    }

    private static void Report(Network network, GtfsLoadStats stats, TimeSpan elapsed, ILogger log)
    {
        var today = network.Trips.Values.Where(t => t.ServiceDate == network.ServiceDate).ToList();
        var perOperator = today.GroupBy(t => t.Operator)
            .OrderByDescending(g => g.Count())
            .Select(g => $"{g.Key}={g.Count()}");

        log.LogInformation(
            "GTFS {Version}: export date {FileDate}, {ScopeStops} stops in the box ({Stops} kept), {Trips} trips in window " +
            "({Today} on {ServiceDate}), {Patterns} patterns, loaded in {Seconds:0.0}s, heap {HeapMb} MB, peak working set {PeakMb} MB.",
            network.Version, network.SourceFileDate, network.ScopeStops.Count, network.Stops.Count, network.Trips.Count,
            today.Count, network.ServiceDate, network.Patterns.Count, elapsed.TotalSeconds,
            GC.GetTotalMemory(false) / (1024 * 1024), Process.GetCurrentProcess().PeakWorkingSet64 / (1024 * 1024));
        log.LogInformation("GTFS trips on {ServiceDate} by operator: {Operators}", network.ServiceDate,
            string.Join(", ", perOperator));

        foreach (var warning in Check(network, stats))
        {
            log.LogWarning("GTFS check: {Warning}", warning);
        }
    }

    /// <summary>Freshness and sanity warnings for a loaded network; empty when everything looks right.</summary>
    internal static IReadOnlyList<string> Check(Network network, GtfsLoadStats stats)
    {
        var warnings = new List<string>();

        if (network.SourceFileDate is { } fileDate)
        {
            var age = network.ServiceDate.DayNumber - fileDate.DayNumber;
            if (age > StaleAfterDays)
            {
                warnings.Add($"the zip was exported on {fileDate:yyyy-MM-dd}, {age} days before the service date; the timetable may be stale.");
            }
        }
        else
        {
            warnings.Add("the zip has no export date, so its age is unknown.");
        }

        if (network.ScopeStops.Count == 0)
        {
            warnings.Add("no stops lie inside the scope bounding box; check the box.");
        }

        var operatorsToday = network.Trips.Values
            .Where(t => t.ServiceDate == network.ServiceDate)
            .Select(t => t.Operator)
            .ToHashSet(StringComparer.Ordinal);
        if (operatorsToday.Count == 0)
        {
            warnings.Add("no trips run in the scope on the service date.");
        }

        var silent = stats.OperatorsWithScopeTrips.Where(o => !operatorsToday.Contains(o)).Order(StringComparer.Ordinal).ToList();
        if (silent.Count > 0 && operatorsToday.Count > 0)
        {
            warnings.Add($"operators with trips in the scope in this feed have none on the service date: {string.Join(", ", silent)}.");
        }

        if (stats.ScopeServices > 0 &&
            (double)stats.ScopeServicesEndingSoon / stats.ScopeServices > EndingSoonWarnFraction)
        {
            warnings.Add($"{stats.ScopeServicesEndingSoon} of {stats.ScopeServices} in-scope services end within 7 days of the service date.");
        }

        if (stats.UnknownStopRows > 0)
        {
            warnings.Add($"{stats.UnknownStopRows} stop_times rows name a stop that is missing from stops.txt and were dropped.");
        }

        return warnings;
    }
}
