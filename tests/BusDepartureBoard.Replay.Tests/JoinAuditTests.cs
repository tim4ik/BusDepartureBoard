using BusDepartureBoard.Domain;
using BusDepartureBoard.Engine.Tracking;
using BusDepartureBoard.Replay.Join;

namespace BusDepartureBoard.Replay.Tests;

public class JoinTallyTests
{
    private static readonly DateOnly Monday = new(2026, 11, 23);
    private static readonly DateTimeOffset Nine = new(2026, 11, 23, 9, 0, 0, TimeSpan.Zero);

    /// <summary>FYOR line 4 leaves 450A at 09:00 as t1 (outbound, VJ1, blk1), and again as t2 on the same minute.</summary>
    private static Network NetworkWith(params string[] tripIds)
    {
        var trips = new Dictionary<TripRef, Trip>();
        var refs = new List<TripRef>();
        foreach (var id in tripIds)
        {
            var trip = new Trip("bods:" + id, "FYOR", "4", TravelDirection.Outbound, "City", "blk1", "VJ1", "p", Monday, []);
            var tripRef = new TripRef(trip.TripId, Monday);
            trips[tripRef] = trip;
            refs.Add(tripRef);
        }

        return new Network
        {
            Version = "test",
            ServiceDate = Monday,
            Stops = new Dictionary<string, Stop> { ["450A"] = new("450A", "Origin", 53.95, -1.05) },
            Trips = trips,
            TripsByOrigin = new Dictionary<OriginKey, IReadOnlyList<TripRef>>
            {
                [new OriginKey("FYOR", "4", "450A", Nine)] = refs,
            },
        };
    }

    private static VehiclePing Ping(
        string? line = "4", string? origin = "450A", DateTimeOffset? aimed = null, TravelDirection? direction = TravelDirection.Outbound,
        string? journey = null, string? block = null, string op = "FYOR") =>
        new(new VehicleId(op, "v1"), Nine, 53.95, -1.05, null, line, null, direction, origin,
            origin is null ? null : aimed ?? Nine, journey, block);

    private static JoinTally Observe(Network network, params VehiclePing[] pings)
    {
        var lines = network.Trips.Values.Select(t => (t.Operator, t.Line)).ToHashSet();
        var tally = new JoinTally();
        foreach (var ping in pings)
        {
            tally.Observe(ping, network, lines);
        }

        return tally;
    }

    [Fact]
    public void A_key_that_matches_one_trip_is_counted_and_its_direction_paired()
    {
        var tally = Observe(NetworkWith("t1"), Ping());

        Assert.Equal((1, 1, 1, 0, 0), (tally.Pings, tally.Keyed, tally.One, tally.Zero, tally.Several));
        Assert.Equal(1, tally.Directions[(TravelDirection.Outbound, TravelDirection.Outbound)]);
    }

    [Fact]
    public void A_key_that_matches_two_trips_is_ambiguous_and_pairs_no_direction()
    {
        var tally = Observe(NetworkWith("t1", "t2"), Ping());

        Assert.Equal(1, tally.Several);
        Assert.Empty(tally.Directions);
    }

    [Fact]
    public void A_miss_is_explained_by_the_first_thing_that_is_wrong()
    {
        var network = NetworkWith("t1");
        var tally = Observe(network,
            Ping(origin: "999Z"),                                     // origin is not in GTFS
            Ping(line: "99"),                                         // the operator has no such line
            Ping(aimed: Nine.AddMinutes(5)));                         // right line and origin, wrong time

        Assert.Equal((3, 3), (tally.Keyed, tally.Zero));
        Assert.Equal((1, 1, 1), (tally.ZeroUnknownOrigin, tally.ZeroUnknownLine, tally.ZeroTimeMismatch));
    }

    [Fact]
    public void A_ping_without_a_line_origin_or_time_is_not_keyed_but_is_still_counted()
    {
        var tally = Observe(NetworkWith("t1"), Ping(line: null), Ping(origin: null));

        Assert.Equal((2, 0), (tally.Pings, tally.Keyed));
        Assert.Equal((1, 1), (tally.OriginSeen, tally.OriginKnown));
    }

    [Fact]
    public void Journey_and_block_refs_are_compared_with_the_matched_trips_codes()
    {
        var tally = Observe(NetworkWith("t1"),
            Ping(journey: "VJ1", block: "blk1"),
            Ping(journey: "SOMETHING-ELSE", block: "other"),
            Ping());

        Assert.Equal((2, 1), (tally.JourneyRefSeen, tally.JourneyRefEqualsCode));
        Assert.Equal((2, 1), (tally.BlockRefSeen, tally.BlockRefEqualsBlockId));
    }

    [Fact]
    public void Tally_groups_pings_by_operator_and_the_report_prints_percentages()
    {
        var network = NetworkWith("t1");
        var tallies = JoinAudit.Tally([Ping(), Ping(op: "EYMS"), Ping(aimed: Nine.AddMinutes(5))], network);

        Assert.Equal(["EYMS", "FYOR"], tallies.Keys.Order(StringComparer.Ordinal));
        Assert.Equal(2, tallies["FYOR"].Pings);

        var output = new StringWriter();
        JoinAuditReport.Write(output, tallies);
        Assert.Contains("FYOR", output.ToString());
        Assert.Contains("50.0%", output.ToString());
        Assert.Equal("-", AuditFormat.Pct(0, 0));
    }
}

public class JoinAuditArgsTests
{
    [Fact]
    public void Source_and_zip_are_required_and_options_are_read_wherever_they_appear()
    {
        var args = JoinAuditArgs.Parse(["--date", "2026-11-23", "pings", "gtfs.zip", "--config", "a.json"], out var error);

        Assert.Null(error);
        Assert.Equal(new JoinAuditArgs("pings", "gtfs.zip", new DateOnly(2026, 11, 23), "a.json"), args);
    }

    [Theory]
    [InlineData("pings")]
    [InlineData("pings", "gtfs.zip", "extra")]
    public void The_wrong_number_of_positional_arguments_shows_the_usage(params string[] args)
    {
        Assert.Null(JoinAuditArgs.Parse(args, out var error));
        Assert.Equal(JoinAuditArgs.Usage, error);
    }

    [Theory]
    [InlineData("--date")]
    [InlineData("--config")]
    public void An_option_without_a_value_is_rejected(string option)
    {
        Assert.Null(JoinAuditArgs.Parse(["pings", "gtfs.zip", option], out var error));
        Assert.Contains(option, error);
    }

    [Fact]
    public void A_malformed_date_is_rejected()
    {
        Assert.Null(JoinAuditArgs.Parse(["pings", "gtfs.zip", "--date", "23/11/2026"], out var error));
        Assert.Contains("yyyy-MM-dd", error);
    }
}

public class ScopeConfigTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "scope-config-" + Guid.NewGuid().ToString("N"));

    public ScopeConfigTests() => Directory.CreateDirectory(_dir);

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private string Write(string json)
    {
        var path = Path.Combine(_dir, "appsettings.json");
        File.WriteAllText(path, json);
        return path;
    }

    [Fact]
    public void The_scope_box_and_zone_come_from_the_config_file()
    {
        var path = Write("""
            { "BusEta": {
                "Scope": { "BoundingBox": { "MinLat": 53.9, "MaxLat": 54.0, "MinLon": -1.2, "MaxLon": -1.0 }, "Operators": "FYOR",
                           "TimeZone": "Europe/Paris" } } }
            """);

        var config = ScopeConfig.Load(path);

        Assert.True(config.Scope.BoundingBox.Contains(53.95, -1.1));
        Assert.False(config.Scope.BoundingBox.Contains(55, -1.1));
        Assert.Equal(["FYOR"], config.Scope.OperatorFilter());
        Assert.Equal("Europe/Paris", config.Zone.Id);
    }

    [Fact]
    public void Tracking_thresholds_come_from_the_config_file_and_default_when_absent()
    {
        var tuned = ScopeConfig.Load(Write("{ \"BusEta\": { \"Scope\": { \"TimeZone\": \"UTC\" }, \"Tracking\": { \"OffRouteMeters\": 100 } } }"));
        var plain = ScopeConfig.Load(Write("{ \"BusEta\": { \"Scope\": { \"TimeZone\": \"UTC\" } } }"));

        Assert.Equal(100, tuned.Tracking.OffRouteMeters);
        Assert.Equal(new TrackingOptions().SeedWindowMeters, tuned.Tracking.SeedWindowMeters);
        Assert.Equal(new TrackingOptions(), plain.Tracking);
    }

    [Fact]
    public void A_missing_or_unknown_zone_is_an_argument_error()
    {
        Assert.Throws<ArgumentException>(() => ScopeConfig.Load(Write("{ \"BusEta\": { \"Scope\": { } } }")));
        Assert.Throws<ArgumentException>(
            () => ScopeConfig.Load(Write("{ \"BusEta\": { \"Scope\": { \"TimeZone\": \"Mars/Olympus\" } } }")));
    }

    [Fact]
    public void Prediction_and_block_link_thresholds_come_from_the_config_file()
    {
        var config = ScopeConfig.Load(Write(
            "{ \"BusEta\": { \"Scope\": { \"TimeZone\": \"UTC\" }, \"Prediction\": { \"AtTerminusMeters\": 250 }, " +
            "\"BlockLinks\": { \"MaxTerminusMeters\": 150 } } }"));

        Assert.Equal(250, config.Prediction.AtTerminusMeters);
        Assert.Equal(150, config.BlockLinks.MaxTerminusMeters);
    }

    [Fact]
    public void A_missing_file_is_an_argument_error()
    {
        Assert.Throws<ArgumentException>(() => ScopeConfig.Load(Path.Combine(_dir, "nope.json")));
    }
}
