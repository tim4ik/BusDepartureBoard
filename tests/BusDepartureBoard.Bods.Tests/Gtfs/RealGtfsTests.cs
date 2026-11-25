using System.Diagnostics;
using BusDepartureBoard.Bods.Gtfs;
using BusDepartureBoard.Domain;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit.Abstractions;

namespace BusDepartureBoard.Bods.Tests.Gtfs;

/// <summary>
/// Runs the loader against the cached real Yorkshire zip (<c>data/gtfs/yorkshire.zip</c>, downloaded by the API on
/// startup). xunit 2 cannot skip at runtime, so without the zip the test reports and returns.
/// </summary>
public class RealGtfsTests(ITestOutputHelper output)
{
    private static string? FindZip()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            var candidate = Path.Combine(dir.FullName, "data", "gtfs", "yorkshire.zip");
            if (File.Exists(candidate))
            {
                return candidate;
            }
        }

        return null;
    }

    [Fact]
    public void The_real_zip_loads_into_a_plausible_york_network()
    {
        var zip = FindZip();
        if (zip is null)
        {
            output.WriteLine("data/gtfs/yorkshire.zip not found; skipped.");
            return;
        }

        // The date matters little: pick a weekday inside the file's calendar.
        var date = new DateOnly(2026, 11, 23);
        var scope = new ScopeOptions { BoundingBox = MiniGtfs.York.BoundingBox };

        var clock = Stopwatch.StartNew();
        var network = GtfsNetworkLoader.Load(zip, date, scope, MiniGtfs.London, NullLogger.Instance);
        output.WriteLine($"{network.Version}: {network.ScopeStops.Count} scope stops, {network.Trips.Count} trips, " +
            $"{network.Patterns.Count} patterns in {clock.Elapsed.TotalSeconds:0.0}s");

        Assert.InRange(clock.Elapsed.TotalSeconds, 0, 60);   // Block 3 load-time target
        Assert.InRange(network.ScopeStops.Count, 500, 3000); // 944 on 23 Nov 2026
        Assert.True(network.Trips.Count > 1000);
        Assert.Contains(network.Trips.Values, t => t.Operator == "FYOR" && t.ServiceDate == date);
        Assert.Equal("First York", network.Operators["FYOR"]);

        // Every pattern's stops are known, and stop distances never go backwards.
        foreach (var pattern in network.Patterns.Values)
        {
            Assert.All(pattern.StopAtcoCodes, s => Assert.Contains(s, network.Stops.Keys));
            Assert.True(pattern.StopDistances.Zip(pattern.StopDistances.Skip(1), (a, b) => b >= a).All(x => x));
        }

        // Boards are sorted and only list boardable stops.
        var busiest = network.ScheduleByStop.MaxBy(kv => kv.Value.Length);
        output.WriteLine($"busiest stop {busiest.Key}: {busiest.Value.Length} departures in the window");
        Assert.True(busiest.Value.Zip(busiest.Value.Skip(1), (a, b) => a.At <= b.At).All(x => x));
        Assert.All(busiest.Value, d => Assert.True(d.Trip.StopTimes[d.StopIndex].CanBoard));
    }
}
