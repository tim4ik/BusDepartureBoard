using System.Diagnostics;
using BusDepartureBoard.Domain;
using Microsoft.Extensions.Logging;

namespace BusDepartureBoard.Bods.Gtfs;

/// <summary>What the loader says about a finished load: a summary, and freshness and sanity warnings.</summary>
internal static class GtfsLoadReport
{
    /// <summary>The zip is flagged when its export date is more than this many days before the service date.</summary>
    internal const int StaleAfterDays = 3;

    /// <summary>Flag the feed when more than this share of in-scope services end within a week.</summary>
    internal const double EndingSoonWarnFraction = 0.25;

    public static void Log(Network network, GtfsLoadStats stats, TimeSpan elapsed, ILogger log)
    {
        var today = network.Trips.Values.Where(t => t.ServiceDate == network.ServiceDate).ToList();
        var perOperator = today.GroupBy(t => t.Operator)
            .OrderByDescending(g => g.Count())
            .Select(g => $"{g.Key}={g.Count()}");

        using var process = Process.GetCurrentProcess();
        log.LogInformation(
            "GTFS {Version}: export date {FileDate}, {ScopeStops} stops in the box ({Stops} kept), {Trips} trips in window " +
            "({Today} on {ServiceDate}), {Patterns} patterns, loaded in {Seconds:0.0}s, heap {HeapMb} MB, peak working set {PeakMb} MB.",
            network.Version, network.SourceFileDate, network.ScopeStops.Count, network.Stops.Count, network.Trips.Count,
            today.Count, network.ServiceDate, network.Patterns.Count, elapsed.TotalSeconds,
            GC.GetTotalMemory(false) / (1024 * 1024), process.PeakWorkingSet64 / (1024 * 1024));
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
            warnings.Add($"{stats.ScopeServicesEndingSoon} of {stats.ScopeServices} in-scope services end within {GtfsLoadStats.EndingSoonDays} days of the service date.");
        }

        if (stats.UnknownStopRows > 0)
        {
            warnings.Add($"{stats.UnknownStopRows} stop_times rows name a stop that is missing from stops.txt and were dropped.");
        }

        return warnings;
    }
}
