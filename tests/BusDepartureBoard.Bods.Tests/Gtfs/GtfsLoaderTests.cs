using System.Globalization;
using BusDepartureBoard.Bods.Gtfs;
using BusDepartureBoard.Domain;

namespace BusDepartureBoard.Bods.Tests.Gtfs;

public class GtfsLoaderTests
{
    private static Trip Find(Network n, string gtfsTripId, DateOnly date) =>
        n.Trips[new TripRef("bods:" + gtfsTripId, date)];

    private static bool Has(Network n, string gtfsTripId, DateOnly date) =>
        n.Trips.ContainsKey(new TripRef("bods:" + gtfsTripId, date));

    [Fact]
    public void Calendar_rules_and_exceptions_pick_the_active_trips()
    {
        using var gtfs = new MiniGtfs();
        var monday = gtfs.Load();

        Assert.True(Has(monday, "t1", MiniGtfs.Monday));           // weekday service
        Assert.True(Has(monday, "satcoach", MiniGtfs.Monday));     // Saturday service added on this Monday
        Assert.False(Has(monday, "expired", MiniGtfs.Monday));     // date range ended 20 Nov
        Assert.False(Has(monday, "outside", MiniGtfs.Monday));     // never touches the box

        var tuesday = gtfs.Load(new DateOnly(2026, 11, 24));
        Assert.False(Has(tuesday, "t1", new DateOnly(2026, 11, 24))); // weekday service removed on the 24th
        Assert.False(Has(tuesday, "t1", MiniGtfs.Monday));            // Monday is D-1 here, and t1 ends at 08:50
    }

    [Fact]
    public void Previous_day_trips_are_kept_only_for_their_after_midnight_tail()
    {
        using var gtfs = new MiniGtfs();
        var network = gtfs.Load();
        var sunday = new DateOnly(2026, 11, 22);

        var tail = Find(network, "tail", sunday);
        Assert.Equal(25 * 3600 + 10 * 60, tail.StopTimes[1].ArrivalSeconds); // 25:10:00

        // Sunday's weekday-only trips are not there at all, and tail is the only D-1 trip.
        Assert.Single(network.Trips.Values, t => t.ServiceDate == sunday);

        // 25:10 on Sunday is 01:10 Monday; London is on GMT, so local equals UTC.
        var at = network.ScheduledDepartures("450B", new DateTimeOffset(2026, 11, 23, 0, 0, 0, TimeSpan.Zero),
            new DateTimeOffset(2026, 11, 23, 3, 0, 0, TimeSpan.Zero));
        // 23:50 is the departure at B; its 25:10 time is at the last stop C, which nobody can board.
        Assert.Empty(at);
        var tailBoarding = network.ScheduledDepartures("450B", new DateTimeOffset(2026, 11, 22, 23, 0, 0, TimeSpan.Zero),
            new DateTimeOffset(2026, 11, 23, 0, 0, 0, TimeSpan.Zero));
        Assert.Equal("bods:tail", Assert.Single(tailBoarding).Trip.TripId);
    }

    [Fact]
    public void Whole_trips_are_kept_when_only_their_middle_is_in_the_box()
    {
        using var gtfs = new MiniGtfs();
        var network = gtfs.Load();
        var t1 = Find(network, "t1", MiniGtfs.Monday);

        Assert.Equal(["450A", "450B", "450C", "450D"], t1.StopTimes.Select(s => s.StopAtcoCode));
        Assert.Contains("450A", network.Stops.Keys);     // out-of-box origin kept: the matcher key needs it
        Assert.DoesNotContain("450A", network.ScopeStops);
        Assert.Contains("450B", network.ScopeStops);
        Assert.DoesNotContain("450X", network.ScopeStops); // a station (location_type 1) is not a boarding stop
        Assert.False(network.ScheduleByStop.ContainsKey("450A"));
    }

    [Fact]
    public void Trips_with_the_same_stops_and_shape_share_a_pattern()
    {
        using var gtfs = new MiniGtfs();
        var network = gtfs.Load();

        var t1 = Find(network, "t1", MiniGtfs.Monday);
        var t2 = Find(network, "t2", MiniGtfs.Monday);
        Assert.Equal(t1.PatternId, t2.PatternId);
        Assert.NotEqual(t1.PatternId, Find(network, "nopickup", MiniGtfs.Monday).PatternId);

        var pattern = network.Patterns[t1.PatternId];
        Assert.Equal(4, pattern.Polyline.Count); // the repeated shape point is dropped
        Assert.Equal(4, pattern.StopDistances.Count);
        Assert.Equal(0, pattern.StopDistances[0], 1);
        Assert.True(pattern.StopDistances.Zip(pattern.StopDistances.Skip(1), (a, b) => b >= a).All(x => x));
        Assert.True(pattern.StopDistances[^1] > 30_000); // Leeds origin to Far End along the shape, about 40 km
    }

    [Fact]
    public void A_trip_without_a_shape_uses_straight_lines_between_stops()
    {
        using var gtfs = new MiniGtfs();
        var network = gtfs.Load();
        var pattern = network.Patterns[Find(network, "nopickup", MiniGtfs.Monday).PatternId];

        Assert.Equal(pattern.StopAtcoCodes.Count, pattern.Polyline.Count);
        var b = network.Stops["450B"];
        Assert.Equal((b.Lat, b.Lon), pattern.Polyline[0]);
        Assert.Equal(0, pattern.StopDistances[0], 1);
        Assert.True(pattern.StopDistances[2] > pattern.StopDistances[1]);
    }

    [Fact]
    public void Blank_times_are_interpolated_and_are_not_timepoints()
    {
        using var gtfs = new MiniGtfs();
        var times = Find(gtfs.Load(), "blank", MiniGtfs.Monday).StopTimes;

        Assert.Equal(10 * 3600 + 10 * 60, times[1].ArrivalSeconds); // halfway between 10:00 and 10:20
        Assert.Equal(times[1].ArrivalSeconds, times[1].DepartureSeconds);
        Assert.False(times[1].IsTimepoint);
        Assert.True(times[0].IsTimepoint);
    }

    [Fact]
    public void Headsign_falls_back_to_the_last_stop_name()
    {
        using var gtfs = new MiniGtfs();
        var network = gtfs.Load();

        Assert.Equal("City Centre", Find(network, "t1", MiniGtfs.Monday).Headsign);
        Assert.Equal("Far End", Find(network, "blank", MiniGtfs.Monday).Headsign);
    }

    [Fact]
    public void Trip_fields_map_from_gtfs()
    {
        using var gtfs = new MiniGtfs();
        var network = gtfs.Load();
        var t1 = Find(network, "t1", MiniGtfs.Monday);

        Assert.Equal("FYOR", t1.Operator);          // agency_noc, which is SIRI's OperatorRef
        Assert.Equal("4", t1.Line);
        Assert.Equal(TravelDirection.Outbound, t1.Direction); // direction_id 0
        Assert.Equal("blk1", t1.BlockId);
        Assert.Equal("VJ1", t1.VehicleJourneyCode);
        Assert.Null(Find(network, "tail", new DateOnly(2026, 11, 22)).BlockId);
        Assert.Equal("First York", network.Operators["FYOR"]);
        Assert.Equal("Coach Co", network.Operators["CCCC"]);
        Assert.Equal(new DateOnly(2026, 11, 23), network.SourceFileDate);
        Assert.Matches(@"^yorkshire-20261123-[0-9a-f]{8}$", network.Version);
    }

    [Fact]
    public void Boardable_stops_list_departures_in_time_order_and_exclude_the_last_stop()
    {
        using var gtfs = new MiniGtfs();
        var network = gtfs.Load();
        var day = new DateTimeOffset(2026, 11, 23, 0, 0, 0, TimeSpan.Zero);

        var atC = network.ScheduledDepartures("450C", day, day.AddDays(1));
        Assert.Contains(atC, d => d.Trip.TripId == "bods:t1" && d.At == day.AddHours(8).AddMinutes(30));
        Assert.DoesNotContain(atC, d => d.Trip.TripId == "bods:nopickup");
        Assert.True(atC.Zip(atC.Skip(1), (a, b) => a.At <= b.At).All(x => x));

        // [from, to) is half-open.
        var atB = network.ScheduledDepartures("450B", day.AddHours(8).AddMinutes(20), day.AddHours(9).AddMinutes(20));
        Assert.Equal(["bods:t1"], atB.Select(d => d.Trip.TripId));

        Assert.Empty(network.ScheduledDepartures("nonexistent", day, day.AddDays(1)));
        Assert.Empty(network.ScheduledDepartures("450B", day.AddDays(1), day));
    }

    [Fact]
    public void Directions_map_from_direction_id_and_blank_means_unknown()
    {
        using var gtfs = new MiniGtfs();
        var network = gtfs.Load();

        Assert.Equal(TravelDirection.Outbound, Find(network, "t1", MiniGtfs.Monday).Direction);
        Assert.Equal(TravelDirection.Inbound, Find(network, "tail", new DateOnly(2026, 11, 22)).Direction);

        using var blank = new MiniGtfs(new()
        {
            ["trips.txt"] = """
                route_id,service_id,trip_id,trip_headsign,direction_id,block_id,shape_id,vehicle_journey_code
                r1,wd,t1,City Centre,,blk1,s1,VJ1
                """,
        });
        Assert.Null(Find(blank.Load(), "t1", MiniGtfs.Monday).Direction);
    }

    [Fact]
    public void Phone_and_arrange_with_driver_stops_can_still_be_boarded()
    {
        using var gtfs = new MiniGtfs(new()
        {
            ["stop_times.txt"] = """
                trip_id,arrival_time,departure_time,stop_id,stop_sequence,pickup_type,drop_off_type,timepoint
                t1,08:00:00,08:00:00,450A,1,0,0,1
                t1,08:20:00,08:20:00,450B,2,2,0,1
                t1,08:30:00,08:30:00,450C,3,3,0,1
                t1,08:50:00,08:50:00,450D,4,0,0,1
                """,
        });
        var network = gtfs.Load();
        var day = new DateTimeOffset(2026, 11, 23, 0, 0, 0, TimeSpan.Zero);

        Assert.Single(network.ScheduledDepartures("450B", day, day.AddDays(1)));
        Assert.Single(network.ScheduledDepartures("450C", day, day.AddDays(1)));
    }

    [Fact]
    public void The_version_identifies_the_zip_contents_without_depending_on_when_it_was_written()
    {
        using var first = new MiniGtfs();
        using var same = new MiniGtfs();
        using var changed = new MiniGtfs(new() { ["feed_info.txt"] = "feed_publisher_name,feed_version\nBODS,20261123_050000\n" });

        Assert.Equal(first.Load().Version, same.Load().Version);
        Assert.NotEqual(first.Load().Version, changed.Load().Version);
    }

    [Fact]
    public void Origin_index_finds_trips_by_operator_line_origin_and_instant()
    {
        using var gtfs = new MiniGtfs();
        var network = gtfs.Load();
        var key = new OriginKey("FYOR", "4", "450A", new DateTimeOffset(2026, 11, 23, 9, 0, 0, TimeSpan.Zero));

        var refs = network.TripsByOrigin[key];
        Assert.Equal(new TripRef("bods:t2", MiniGtfs.Monday), Assert.Single(refs));
    }

    [Fact]
    public void Line_departure_index_finds_trips_whatever_their_origin()
    {
        using var gtfs = new MiniGtfs();
        var network = gtfs.Load();
        var departure = new DateTimeOffset(2026, 11, 23, 9, 0, 0, TimeSpan.Zero);

        var byOrigin = network.TripsByOrigin[new OriginKey("FYOR", "4", "450A", departure)];
        var byLine = network.TripsByLineDeparture[new LineDepartureKey("FYOR", "4", departure)];

        Assert.Equal(byOrigin, byLine);
        Assert.Equal(network.TripsByOrigin.Values.Sum(r => r.Count), network.TripsByLineDeparture.Values.Sum(r => r.Count));
    }

    [Fact]
    public void A_pattern_keeps_the_distance_to_each_polyline_vertex()
    {
        using var gtfs = new MiniGtfs();
        var network = gtfs.Load();

        foreach (var pattern in network.Patterns.Values)
        {
            Assert.Equal(pattern.Polyline.Count, pattern.Cumulative.Length);
            Assert.Equal(0, pattern.Cumulative[0]);
            Assert.Equal(Polylines.CumulativeMeters(pattern.Polyline), pattern.Cumulative);
            Assert.True(pattern.StopDistances[^1] <= pattern.Cumulative[^1] + 1);
        }
    }

    [Fact]
    public void Summer_time_shifts_local_departures_to_utc()
    {
        using var gtfs = new MiniGtfs(new()
        {
            ["calendar.txt"] = """
                service_id,monday,tuesday,wednesday,thursday,friday,saturday,sunday,start_date,end_date
                wd,1,1,1,1,1,1,1,20260101,20271231
                sat,0,0,0,0,0,0,0,20260101,20271231
                sun,0,0,0,0,0,0,0,20260101,20271231
                old,0,0,0,0,0,0,0,20260101,20261120
                """,
            ["calendar_dates.txt"] = "service_id,date,exception_type\n",
        });
        var july = new DateOnly(2026, 7, 6);
        var network = gtfs.Load(july);

        // 08:20 BST is 07:20 UTC.
        var at = network.ScheduledDepartures("450B", new DateTimeOffset(2026, 7, 6, 0, 0, 0, TimeSpan.Zero),
            new DateTimeOffset(2026, 7, 7, 0, 0, 0, TimeSpan.Zero));
        Assert.Contains(at, d => d.Trip.TripId == "bods:t1" && d.At == new DateTimeOffset(2026, 7, 6, 7, 20, 0, TimeSpan.Zero));
    }

    [Fact]
    public void A_byte_order_mark_in_a_header_is_ignored()
    {
        using var gtfs = new MiniGtfs(null, "stops.txt", "trips.txt", "stop_times.txt");
        var network = gtfs.Load();

        Assert.Equal(2, network.ScopeStops.Count);
        Assert.True(Has(network, "t1", MiniGtfs.Monday));
    }

    [Fact]
    public void Numbers_parse_with_the_invariant_culture()
    {
        var original = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = new CultureInfo("de-DE"); // comma decimals
            using var gtfs = new MiniGtfs();
            var network = gtfs.Load();

            Assert.Equal(53.9590, network.Stops["450B"].Lat, 6);
            Assert.Equal(-1.0850, network.Stops["450B"].Lon, 6);
            Assert.Equal(2, network.ScopeStops.Count);
        }
        finally
        {
            CultureInfo.CurrentCulture = original;
        }
    }

    [Fact]
    public void Operator_scope_filters_trips()
    {
        using var gtfs = new MiniGtfs();
        var network = gtfs.Load(scope: new ScopeOptions
        {
            BoundingBox = MiniGtfs.York.BoundingBox,
            Operators = "CCCC",
        });

        Assert.True(Has(network, "satcoach", MiniGtfs.Monday));
        Assert.False(Has(network, "t1", MiniGtfs.Monday));
    }

    [Theory]
    [InlineData("08:05:09", 8 * 3600 + 5 * 60 + 9)]
    [InlineData("8:05:09", 8 * 3600 + 5 * 60 + 9)]
    [InlineData("25:10:00", 25 * 3600 + 10 * 60)]
    [InlineData(" 24:00:00 ", 24 * 3600)]
    public void Times_parse_including_past_midnight(string text, int seconds)
    {
        Assert.True(GtfsFormat.TryParseTime(text, out var parsed));
        Assert.Equal(seconds, parsed);
    }

    [Theory]
    [InlineData("")]
    [InlineData("08:05")]
    [InlineData("08:61:00")]
    [InlineData("ab:cd:ef")]
    public void Malformed_times_are_rejected(string text) => Assert.False(GtfsFormat.TryParseTime(text, out _));

    [Fact]
    public void Check_flags_a_stale_export_and_a_silent_operator()
    {
        using var gtfs = new MiniGtfs(new()
        {
            ["feed_info.txt"] = "feed_publisher_name,feed_version\nBODS,20261110_040000\n",
        });
        var stats = new GtfsLoadStats();
        stats.OperatorsWithScopeTrips.UnionWith(["FYOR", "EYMS"]);
        var warnings = GtfsLoadReport.Check(gtfs.Load(), stats);

        Assert.Contains(warnings, w => w.Contains("2026-11-10", StringComparison.Ordinal));
        Assert.Contains(warnings, w => w.Contains("EYMS", StringComparison.Ordinal));
    }

    [Fact]
    public void Check_is_quiet_for_a_fresh_feed()
    {
        using var gtfs = new MiniGtfs();
        Assert.Empty(GtfsLoadReport.Check(gtfs.Load(), new GtfsLoadStats()));
    }
}

public class PolylineTests
{
    private static readonly (double, double)[] Line = [(54.0, -1.0), (54.0, -0.99), (54.0, -0.98)];

    [Fact]
    public void Stops_project_forward_along_the_line()
    {
        var distances = Polylines.StopDistances(Line, [(54.0001, -1.0), (54.0001, -0.99), (54.0001, -0.98)]);

        Assert.Equal(0, distances[0], 0);
        Assert.Equal(Polylines.CumulativeMeters(Line)[1], distances[1], 0);
        Assert.Equal(Polylines.CumulativeMeters(Line)[2], distances[2], 0);
    }

    [Fact]
    public void A_loop_that_passes_a_place_twice_projects_to_the_earlier_pass_first()
    {
        // Out east, round and back west along the same street.
        (double, double)[] loop = [(54.0, -1.0), (54.0, -0.99), (54.001, -0.99), (54.001, -1.0), (54.0, -1.0)];
        var distances = Polylines.StopDistances(loop, [(54.0, -1.0), (54.0, -0.995), (54.0, -1.0)]);

        Assert.Equal(0, distances[0], 0);
        Assert.True(distances[1] > 0 && distances[1] < distances[2]);
        Assert.Equal(Polylines.CumulativeMeters(loop)[4], distances[2], 0); // the second visit is the end of the loop
    }

    [Fact]
    public void A_minimum_distance_past_the_end_of_the_line_stays_at_the_end()
    {
        var cumulative = Polylines.CumulativeMeters(Line);
        var p = Polylines.Project(Line, cumulative, 54.0, -0.99, minAlongMeters: cumulative[^1] + 100);

        Assert.Equal(Line.Length - 2, p.Segment);
        Assert.Equal(cumulative[^1], p.AlongMeters, 6);
    }

    [Fact]
    public void A_point_behind_the_minimum_distance_is_held_at_it_rather_than_moved_back()
    {
        var cumulative = Polylines.CumulativeMeters(Line);
        // The point sits at the start of the line, but the vehicle is known to be at least one segment along.
        var p = Polylines.Project(Line, cumulative, 54.0, -1.0, minAlongMeters: cumulative[1]);

        Assert.Equal(cumulative[1], p.AlongMeters, 6);
    }

    [Fact]
    public void A_line_of_one_point_projects_to_that_point()
    {
        var p = Polylines.Project([(54.0, -1.0)], [0], 54.001, -1.0);

        Assert.Equal((0, 0), (p.Segment, p.AlongMeters));
        Assert.Equal(111, p.OffsetMeters, 0);
    }

    [Fact]
    public void An_empty_line_is_rejected()
    {
        Assert.Throws<ArgumentException>(() => Polylines.Project([], [], 54.0, -1.0));
    }

    [Fact]
    public void Projection_reports_the_offset_from_the_line()
    {
        var cumulative = Polylines.CumulativeMeters(Line);
        var p = Polylines.Project(Line, cumulative, 54.001, -0.995);

        Assert.Equal(111, p.OffsetMeters, 0);
        Assert.Equal(cumulative[1] / 2, p.AlongMeters, 0); // halfway along the first segment
    }
}
