using BusDepartureBoard.Domain;
using BusDepartureBoard.Engine.Publishing;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Time.Testing;

namespace BusDepartureBoard.ApiService.Tests;

/// <summary>
/// Starts the real API with its pollers and engine switched off, so the tests control exactly what the network, the
/// snapshot and the feed status say. The files it would write go to a temp directory.
/// </summary>
public sealed class ApiFactory(string environment = "Development") : WebApplicationFactory<Program>
{
    public static readonly DateOnly ServiceDate = new(2026, 11, 23);

    /// <summary>08:10 on the service date; London is on GMT in November, so local and UTC agree.</summary>
    public static readonly DateTimeOffset Now = new(2026, 11, 23, 8, 10, 0, TimeSpan.Zero);

    private readonly string _dir = Path.Combine(Path.GetTempPath(), "api-tests-" + Guid.NewGuid().ToString("N"));

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment(environment);
        builder.ConfigureAppConfiguration((_, config) => config.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["BusEta:Database:Path"] = Path.Combine(_dir, "test.db"),
            ["BusEta:Archive:Directory"] = Path.Combine(_dir, "raw"),
            ["BusEta:Bods:GtfsCacheDirectory"] = Path.Combine(_dir, "gtfs"),
            ["BusEta:Bods:GtfsUrl"] = "",
            ["BusEta:Bods:ApiKey"] = "",
        }));
        builder.ConfigureTestServices(services =>
        {
            services.RemoveAll<IHostedService>();
            services.RemoveAll<TimeProvider>();
            services.AddSingleton<TimeProvider>(new FakeTimeProvider(Now));
        });
    }

    /// <summary>Publishes the fixture network and snapshot, as the engine would.</summary>
    public ApiFactory WithFixtures()
    {
        Services.GetRequiredService<NetworkHolder>().Publish(Fixtures.Network());
        Services.GetRequiredService<SnapshotHolder>().Publish(Fixtures.Snapshot());
        return this;
    }

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        if (disposing && Directory.Exists(_dir))
        {
            try
            {
                Directory.Delete(_dir, recursive: true);
            }
            catch (IOException)
            {
            }
        }
    }
}

internal static class Fixtures
{
    public const string Rougier = "3290YYA00922";
    public const string Station = "3290YYA00093";
    public const string OutOfBox = "450A";

    /// <summary>One FYOR trip from an out-of-box stop through Rougier Street to the Station, leaving Rougier at 08:20.</summary>
    public static Network Network()
    {
        var date = ApiFactory.ServiceDate;
        var trip = new Trip(
            TripId: "bods:t1", Operator: "FYOR", Line: "6", Direction: TravelDirection.Outbound, Headsign: "City Centre",
            BlockId: null, VehicleJourneyCode: null, PatternId: "p1", ServiceDate: date,
            StopTimes:
            [
                new TripStopTime(OutOfBox, 8 * 3600, 8 * 3600, true),
                new TripStopTime(Rougier, 8 * 3600 + 20 * 60, 8 * 3600 + 20 * 60, true),
                new TripStopTime(Station, 8 * 3600 + 30 * 60, 8 * 3600 + 30 * 60, true, CanBoard: false),
            ]);

        return new Network
        {
            Version = "test-20261123-abcd1234",
            ServiceDate = date,
            SourceFileDate = new DateOnly(2026, 11, 23),
            Stops = new Dictionary<string, Stop>
            {
                [Rougier] = new(Rougier, "Rougier Street", 53.9590, -1.0850, "Stop RA", "Rougier Street", "NE", "York"),
                [Station] = new(Station, "York Station", 53.9580, -1.0930, "Stop RE", "Station Road", "N", "York"),
                [OutOfBox] = new(OutOfBox, "Leeds Origin", 53.80, -1.50),
            },
            ScopeStops = new HashSet<string> { Rougier, Station },
            Operators = new Dictionary<string, string> { ["FYOR"] = "First York" },
            Trips = new Dictionary<TripRef, Trip> { [new TripRef(trip.TripId, date)] = trip },
            ScheduleByStop = new Dictionary<string, ScheduledDeparture[]>
            {
                [Rougier] = [new ScheduledDeparture(trip, 1, new DateTimeOffset(2026, 11, 23, 8, 20, 0, TimeSpan.Zero))],
            },
        };
    }

    /// <summary>Generation 3: one live departure at Rougier Street and one matched vehicle.</summary>
    public static DepartureSnapshot Snapshot()
    {
        var scheduled = new DateTimeOffset(2026, 11, 23, 8, 20, 0, TimeSpan.Zero);
        var departure = new Departure("bods:t1", "FYOR", "6", "City Centre", scheduled, scheduled.AddMinutes(3),
            EtaSource.Live, 12, null);
        var late = departure with { TripId = "bods:t2", Scheduled = scheduled.AddHours(2), Expected = scheduled.AddHours(2), Source = EtaSource.Schedule };
        return new DepartureSnapshot(
            3, ApiFactory.Now, TimeSpan.FromSeconds(7),
            new Dictionary<string, IReadOnlyList<Departure>>
            {
                [Rougier] = [departure, late],
                // At Station, as the engine leaves it: a bus 1 minute late and one exactly 2 minutes late (inferred), both
                // shown at the timetable time, and one 1 minute early; in board order by the time shown.
                [Station] =
                [
                    departure with { TripId = "bods:early", Expected = scheduled.AddMinutes(-1) },
                    departure with { TripId = "bods:booked", Expected = scheduled, Source = EtaSource.Schedule },
                    departure with { TripId = "bods:edge", Expected = scheduled.AddMinutes(2), Source = EtaSource.Inferred, Shown = scheduled },
                    departure with { TripId = "bods:slight", Expected = scheduled.AddMinutes(1), Shown = scheduled },
                ],
            },
            [new VehicleView(new VehicleId("FYOR", "v1"), 53.9585, -1.0880, 90, "6", TrackState.Matched, "bods:t1", 1234.5, 95.5),
             new VehicleView(new VehicleId("EYMS", "v2"), 53.50, -1.00, null, null, TrackState.Unmatched)],
            LiveTrips: 1);
    }
}
