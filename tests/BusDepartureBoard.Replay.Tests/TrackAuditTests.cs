using System.Globalization;
using System.Text;
using BusDepartureBoard.Domain;
using BusDepartureBoard.Engine.Tracking;
using BusDepartureBoard.Replay.Track;

namespace BusDepartureBoard.Replay.Tests;

public class TrackAuditArgsTests
{
    [Fact]
    public void Archive_zip_and_date_are_required_and_options_are_read_wherever_they_appear()
    {
        var args = TrackAuditArgs.Parse(
            ["--vehicle", "FYOR:12", "arch", "--date", "2026-11-25", "gtfs.zip", "--out", "maps", "--vehicle", "EYMS:7", "--config", "a.json"],
            out var error);

        Assert.Null(error);
        Assert.NotNull(args);
        Assert.Equal(("arch", "gtfs.zip", new DateOnly(2026, 11, 25), "maps", "a.json"),
            (args.ArchiveDir, args.ZipPath, args.Date, args.OutDir, args.ConfigPath));
        Assert.Equal([new VehicleId("FYOR", "12"), new VehicleId("EYMS", "7")], args.Vehicles);
    }

    [Fact]
    public void The_output_directory_defaults_and_no_vehicle_means_the_longest_tracks()
    {
        var args = TrackAuditArgs.Parse(["arch", "gtfs.zip", "--date", "2026-11-25"], out _)!;

        Assert.Equal(TrackAuditArgs.DefaultOutDir, args.OutDir);
        Assert.Empty(args.Vehicles);
    }

    [Theory]
    [InlineData("arch", "gtfs.zip")] // no date
    [InlineData("arch", "--date", "2026-11-25")] // no zip
    public void Missing_required_arguments_show_the_usage(params string[] args)
    {
        Assert.Null(TrackAuditArgs.Parse(args, out var error));
        Assert.Equal(TrackAuditArgs.Usage, error);
    }

    [Theory]
    [InlineData("--date")]
    [InlineData("--vehicle")]
    [InlineData("--out")]
    [InlineData("--config")]
    public void An_option_without_a_value_is_rejected(string option)
    {
        Assert.Null(TrackAuditArgs.Parse(["arch", "gtfs.zip", "--date", "2026-11-25", option], out var error));
        Assert.Contains(option, error);
    }

    [Theory]
    [InlineData("FYOR")]
    [InlineData(":12")]
    [InlineData("FYOR:")]
    public void A_vehicle_must_be_operator_colon_ref(string vehicle)
    {
        Assert.Null(TrackAuditArgs.Parse(["arch", "gtfs.zip", "--date", "2026-11-25", "--vehicle", vehicle], out var error));
        Assert.Contains("OP:REF", error);
    }

    [Fact]
    public void A_malformed_date_is_rejected()
    {
        Assert.Null(TrackAuditArgs.Parse(["arch", "gtfs.zip", "--date", "25/11/2026"], out var error));
        Assert.Contains("yyyy-MM-dd", error);
    }
}

public class TrackAuditTests
{
    private static readonly DateOnly Day = new(2026, 11, 25);
    private static readonly DateTimeOffset Eight = new(2026, 11, 25, 8, 0, 0, TimeSpan.Zero);
    private const double MetersPerDegree = 6_371_008.8 * Math.PI / 180.0;

    private static (double Lat, double Lon) At(double east) =>
        (54.0, -1.0 + east / (MetersPerDegree * Math.Cos(54.0 * Math.PI / 180.0)));

    /// <summary>One trip on a straight 3 km road with stops every kilometre, leaving S0 at 08:00 (1000 m a minute).</summary>
    private static Network RoadNetwork()
    {
        var line = new[] { At(0), At(1000), At(2000), At(3000) };
        var cumulative = Polylines.CumulativeMeters(line);
        var pattern = new Pattern("p1", ["S0", "S1", "S2", "S3"], line, Polylines.StopDistances(line, cumulative, line), cumulative);
        var times = Enumerable.Range(0, 4).Select(i => new TripStopTime("S" + i, 8 * 3600 + 60 * i, 8 * 3600 + 60 * i, true)).ToArray();
        var trip = new Trip("t1", "FYOR", "4", TravelDirection.Outbound, "End", null, null, "p1", Day, times);
        return new Network
        {
            Version = "test",
            ServiceDate = Day,
            Stops = Enumerable.Range(0, 4).ToDictionary(i => "S" + i, i => new Stop("S" + i, "Stop", line[i].Item1, line[i].Item2)),
            Patterns = new Dictionary<string, Pattern> { ["p1"] = pattern },
            Trips = new Dictionary<TripRef, Trip> { [new TripRef("t1", Day)] = trip },
            TripsByOrigin = new Dictionary<OriginKey, IReadOnlyList<TripRef>>
            {
                [new OriginKey("FYOR", "4", "S0", Eight)] = [new TripRef("t1", Day)],
            },
        };
    }

    /// <summary>A SIRI-VM response with one vehicle: recorded at, metres east, and the trip key.</summary>
    private static (DateTimeOffset FetchedAt, byte[] Body) Response(DateTimeOffset fetchedAt, DateTimeOffset recordedAt, double east)
    {
        var (lat, lon) = At(east);
        string Time(DateTimeOffset t) => t.ToString("yyyy-MM-dd'T'HH:mm:ssK", CultureInfo.InvariantCulture);
        var xml = $"""
            <Siri xmlns="http://www.siri.org.uk/siri"><ServiceDelivery><VehicleMonitoringDelivery>
            <VehicleActivity><RecordedAtTime>{Time(recordedAt)}</RecordedAtTime><MonitoredVehicleJourney>
            <LineRef>4</LineRef><DirectionRef>outbound</DirectionRef><OperatorRef>FYOR</OperatorRef>
            <OriginRef>S0</OriginRef><OriginAimedDepartureTime>{Time(Eight)}</OriginAimedDepartureTime>
            <VehicleLocation><Longitude>{lon.ToString("R", CultureInfo.InvariantCulture)}</Longitude><Latitude>{lat.ToString("R", CultureInfo.InvariantCulture)}</Latitude></VehicleLocation>
            <Bearing>90</Bearing><VehicleRef>V1</VehicleRef></MonitoredVehicleJourney></VehicleActivity>
            </VehicleMonitoringDelivery></ServiceDelivery></Siri>
            """;
        return (fetchedAt, Encoding.UTF8.GetBytes(xml));
    }

    private static async IAsyncEnumerable<(DateTimeOffset FetchedAt, byte[] Body)> Responses(
        params (DateTimeOffset FetchedAt, byte[] Body)[] responses)
    {
        foreach (var response in responses)
        {
            yield return response;
            await Task.Yield();
        }
    }

    private static Task<TrackAuditResult> ReplayFixture() => TrackAudit.ReplayAsync(
        Responses(
            Response(Eight.AddSeconds(13), Eight.AddSeconds(10), 100),
            Response(Eight.AddSeconds(28), Eight.AddSeconds(10), 100), // the same ping again: a repeat
            Response(Eight.AddSeconds(43), Eight.AddSeconds(39), 600),
            Response(Eight.AddSeconds(58), Eight.AddSeconds(55), 1050), // crosses S1
            (Eight.AddSeconds(73), Encoding.UTF8.GetBytes("<html>not siri</html>"))),
        RoadNetwork(), TimeZoneInfo.Utc, new TrackingOptions());

    [Fact]
    public async Task A_replay_counts_the_outcomes_repeats_and_passages_of_each_operator()
    {
        var result = await ReplayFixture();

        Assert.Equal((4, 1), (result.Responses, result.UnreadableResponses));
        var audit = result.ByOperator["FYOR"];
        Assert.Equal(3, audit.Totals.FreshPings);
        Assert.Equal(1, audit.Totals.RepeatsDropped);
        Assert.Equal(1, audit.Totals.Outcome(MatchOutcome.Matched));
        Assert.Equal(1, audit.Totals.Passages);
        Assert.Equal(1.0, audit.MatchRate);
    }

    [Fact]
    public void Vehicle_hours_count_only_time_on_a_matched_trip()
    {
        var network = RoadNetwork();
        var pattern = network.Patterns["p1"];
        var vehicle = new VehicleId("FYOR", "V1");
        AuditStep Step(DateTimeOffset at, ProgressKind kind) =>
            new(vehicle, at, 54, -1, kind, 0, 0, 0, new TripRef("t1", Day), pattern);

        // 07:00–08:00 and 17:00–18:00, a step every 30 s, with one 4-minute gap (lost) in the morning run.
        var steps = new List<AuditStep>();
        foreach (var start in new[] { Eight.AddHours(-1), Eight.AddHours(9) })
        {
            steps.Add(Step(start, ProgressKind.Seeded));
            for (var s = 30; s <= 3600; s += 30)
            {
                if (start < Eight && s is > 600 and < 840)
                {
                    continue;
                }

                steps.Add(Step(start.AddSeconds(s), ProgressKind.Advanced));
            }
        }

        var hours = TrackAudit.TrackedHours(steps, new TrackingOptions().LostAfter);

        Assert.Equal(2 - 240.0 / 3600, hours, 6);
    }

    [Fact]
    public async Task A_replay_measures_how_well_the_matched_vehicle_was_tracked()
    {
        var result = await ReplayFixture();

        var audit = result.ByOperator["FYOR"];
        Assert.Equal(2, audit.TrackedPings); // the seed is not a tracked ping
        Assert.Equal((0, 0), (audit.BackwardJumps, audit.OffRoutePings));
        Assert.Equal(1, audit.Vehicles);
        Assert.True(audit.OffsetPercentile(0.9) < 1, "the pings are on the road");
        Assert.Equal(new VehicleId("FYOR", "V1"), Assert.Single(result.LongestTracks(5)));

        var distances = result.Steps[new VehicleId("FYOR", "V1")].Select(s => s.DistanceAlongMeters).ToList();
        Assert.Equal(distances.Order(), distances); // d rises monotonically
        Assert.Equal(1050, distances[^1], 1);
    }

    [Fact]
    public async Task The_report_prints_one_block_per_operator()
    {
        var result = await ReplayFixture();
        var output = new StringWriter();

        TrackAuditReport.Write(output, result);

        var text = output.ToString();
        Assert.Contains("FYOR", text);
        Assert.Contains("match rate            100.0%", text);
        Assert.Contains("passages              1", text);
        Assert.Equal("-", TrackAuditReport.Pct(null));
    }

    [Fact]
    public async Task The_map_page_holds_the_pattern_the_raw_pings_and_the_snapped_points()
    {
        var result = await ReplayFixture();
        var vehicle = new VehicleId("FYOR", "V1");

        var html = TrackAuditMap.Render(vehicle, result.Steps[vehicle]);

        Assert.Contains("L.map(", html);
        Assert.Contains("FYOR:V1", html);
        Assert.Contains("\"kind\":\"Advanced\"", html);
        Assert.Contains("\"sLat\":", html);
        Assert.Equal("track-FYOR-V1.html", TrackAuditMap.FileName(vehicle));
        Assert.Equal("track-OP_X-a_b.html", TrackAuditMap.FileName(new VehicleId("OP/X", "a b")));
    }

    [Fact]
    public async Task The_map_shows_the_longest_run_between_seeds_so_d_never_steps_back()
    {
        var result = await ReplayFixture();
        var real = result.Steps[new VehicleId("FYOR", "V1")];
        AuditStep Step(ProgressKind kind, double d) => real[0] with { Kind = kind, DistanceAlongMeters = d };
        var steps = new[]
        {
            Step(ProgressKind.Seeded, 4000), Step(ProgressKind.Advanced, 4100), // a short run first
            Step(ProgressKind.Seeded, 100), Step(ProgressKind.Advanced, 200), Step(ProgressKind.Advanced, 300),
        };

        var run = TrackAuditMap.LongestRun(steps);

        Assert.Equal([100, 200, 300], run.Select(s => s.DistanceAlongMeters));
    }

    [Fact]
    public async Task A_vehicle_ref_cannot_close_the_script_element_of_the_map_page()
    {
        var result = await ReplayFixture();
        var vehicle = new VehicleId("FYOR", "V1");
        var steps = result.Steps[vehicle].Select(s => s with { Vehicle = new VehicleId("FYOR", "</script><b>") }).ToList();

        var html = TrackAuditMap.Render(new VehicleId("FYOR", "</script><b>"), steps);

        Assert.Equal(1, CountOf(html, "</script>") - 1); // only the Leaflet include's closing tag and our own, no injected one
    }

    private static int CountOf(string text, string needle)
    {
        var count = 0;
        for (var i = text.IndexOf(needle, StringComparison.Ordinal); i >= 0; i = text.IndexOf(needle, i + 1, StringComparison.Ordinal))
        {
            count++;
        }

        return count;
    }
}
