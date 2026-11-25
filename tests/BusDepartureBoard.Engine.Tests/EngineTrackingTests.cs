using BusDepartureBoard.Domain;
using BusDepartureBoard.Engine.Prediction;
using BusDepartureBoard.Engine.Tracking;
using static BusDepartureBoard.Engine.Tests.TestNetwork;

namespace BusDepartureBoard.Engine.Tests;

/// <summary>Engine ticks 1–4: ingest, match and project, passages, stale and lost. Everything runs in UTC on a straight road.</summary>
public class EngineTrackingTests
{
    private static Engine NewEngine(Network net) =>
        new(net, new LineOriginTimeMatcher(), new ScheduleDelayPredictor(TimeZoneInfo.Utc), TimeZoneInfo.Utc, new TrackingOptions());

    private static Engine EngineWithOneTrip(out Network net)
    {
        net = StraightWithOneTrip(out _);
        return NewEngine(net);
    }

    private static TickResult Tick(Engine engine, DateTimeOffset now, params VehiclePing[] pings) =>
        engine.Apply(new PingBatch(now, pings), now);

    private static VehicleView View(TickResult result, string vehicle = "V1") =>
        result.Snapshot.Vehicles.Single(v => v.Vehicle.VehicleRef == vehicle);

    // --- Ingest ---------------------------------------------------------------------------------------------------

    [Fact]
    public void A_ping_already_seen_is_dropped_as_a_repeat()
    {
        var engine = EngineWithOneTrip(out _);
        var ping = Ping(Eight.AddSeconds(10), 100);
        Tick(engine, Eight.AddSeconds(12), ping);

        var again = Tick(engine, Eight.AddSeconds(27), ping);

        var stats = again.Stats.ByOperator["OP"];
        Assert.Equal((1, 0), (stats.RepeatsDropped, stats.FreshPings));
        Assert.Single(again.Snapshot.Vehicles);
    }

    [Fact]
    public void An_older_ping_than_the_tracks_last_is_dropped_too()
    {
        var engine = EngineWithOneTrip(out _);
        Tick(engine, Eight.AddSeconds(30), Ping(Eight.AddSeconds(30), 400));

        var result = Tick(engine, Eight.AddSeconds(32), Ping(Eight.AddSeconds(20), 300));

        Assert.Equal(1, result.Stats.ByOperator["OP"].RepeatsDropped);
        Assert.Equal(400, View(result).DistanceAlongMeters!.Value, 1);
    }

    [Fact]
    public void Pings_from_the_future_or_long_ago_are_dropped_and_create_no_track()
    {
        var engine = EngineWithOneTrip(out _);
        var now = Eight.AddMinutes(5);

        var result = Tick(engine, now,
            Ping(now.AddSeconds(61), 100, vehicle: "future"),
            Ping(now.AddSeconds(-121), 100, vehicle: "old"));

        var stats = result.Stats.ByOperator["OP"];
        Assert.Equal((1, 1, 0), (stats.FutureDropped, stats.StaleOnArrivalDropped, stats.FreshPings));
        Assert.Empty(result.Snapshot.Vehicles);
        Assert.Equal(0, engine.TrackCount);
    }

    [Fact]
    public void Pings_within_a_batch_are_applied_oldest_first()
    {
        var engine = EngineWithOneTrip(out _);
        var now = Eight.AddSeconds(60);

        var result = Tick(engine, now, Ping(now, 900), Ping(now.AddSeconds(-30), 500));

        Assert.Equal(900, View(result).DistanceAlongMeters!.Value, 1);
        Assert.Equal(0, result.Stats.ByOperator["OP"].RepeatsDropped);
    }

    // --- Match and project ----------------------------------------------------------------------------------------

    [Fact]
    public void A_keyed_vehicle_is_matched_and_the_view_carries_its_trip_and_distance()
    {
        var engine = EngineWithOneTrip(out _);

        var result = Tick(engine, Eight.AddSeconds(30), Ping(Eight.AddSeconds(30), 520));

        var view = View(result);
        Assert.Equal(TrackState.Matched, view.State);
        Assert.Equal("t1", view.TripId);
        Assert.Equal(520, view.DistanceAlongMeters!.Value, 1);
        Assert.Equal("1", view.Line);
        Assert.Equal(1, result.Stats.ByOperator["OP"].Outcome(MatchOutcome.Matched));
    }

    [Fact]
    public void A_vehicle_without_a_key_stays_unmatched_but_is_on_the_map()
    {
        var engine = EngineWithOneTrip(out _);

        var result = Tick(engine, Eight, Ping(Eight, 100, keyed: false));

        var view = View(result);
        Assert.Equal(TrackState.Unmatched, view.State);
        Assert.Null(view.TripId);
        Assert.Null(view.DistanceAlongMeters);
        Assert.Equal(1, result.Stats.ByOperator["OP"].Outcome(MatchOutcome.NoKey));
    }

    [Fact]
    public void The_distance_never_decreases_as_the_bus_jitters()
    {
        var engine = EngineWithOneTrip(out _);
        Tick(engine, Eight.AddSeconds(30), Ping(Eight.AddSeconds(30), 500));

        var jitter = Tick(engine, Eight.AddSeconds(40), Ping(Eight.AddSeconds(40), 480));
        var jump = Tick(engine, Eight.AddSeconds(50), Ping(Eight.AddSeconds(50), 300));

        Assert.Equal(500, View(jitter).DistanceAlongMeters!.Value, 1);
        Assert.Equal(500, View(jump).DistanceAlongMeters!.Value, 1);
        Assert.Equal(1, jump.Stats.ByOperator["OP"].BackwardJumps);
    }

    [Fact]
    public void Five_off_route_pings_in_a_row_drop_the_trip_and_an_on_route_ping_resets_the_count()
    {
        var engine = EngineWithOneTrip(out _);
        var t = Eight.AddSeconds(10);
        Tick(engine, t, Ping(t, 100));

        TickResult Away()
        {
            t = t.AddSeconds(10);
            return Tick(engine, t, Ping(t, 100, north: 500));
        }

        TickResult Back()
        {
            t = t.AddSeconds(10);
            return Tick(engine, t, Ping(t, 100));
        }

        for (var i = 0; i < 4; i++)
        {
            Assert.Equal(TrackState.Matched, View(Away()).State);
        }

        Back(); // resets the count
        for (var i = 0; i < 4; i++)
        {
            Assert.Equal(TrackState.Matched, View(Away()).State);
        }

        var fifth = Away();

        var view = View(fifth);
        Assert.Equal(TrackState.OffRoute, view.State);
        Assert.Null(view.TripId);
        Assert.Equal(1, fifth.Stats.ByOperator["OP"].Unmatches);

        // The next ping on the road matches from scratch.
        var rematched = Back();
        Assert.Equal(TrackState.Matched, View(rematched).State);
        Assert.Equal(1, rematched.Stats.ByOperator["OP"].Outcome(MatchOutcome.Matched));
    }

    [Fact]
    public void A_bus_on_a_diversion_is_not_matched_again_until_it_is_back_on_the_route()
    {
        var engine = EngineWithOneTrip(out _);
        var t = Eight.AddSeconds(10);
        var east = 100.0;
        Tick(engine, t, Ping(t, east));

        // 100 m off the road: off the route (75 m) but close enough to pass the matcher's check (150 m).
        TickResult Diverted()
        {
            t = t.AddSeconds(10);
            east += 100;
            return Tick(engine, t, Ping(t, east, north: 100));
        }

        for (var i = 0; i < 5; i++)
        {
            Diverted();
        }

        var still = Diverted();

        Assert.Equal(TrackState.OffRoute, View(still).State);
        var stats = still.Stats.ByOperator["OP"];
        Assert.Equal((0, 1, 0), (stats.Outcome(MatchOutcome.Matched), stats.Outcome(MatchOutcome.OffPattern), stats.Unmatches));

        t = t.AddSeconds(10);
        east += 100;
        var back = Tick(engine, t, Ping(t, east));
        Assert.Equal((TrackState.Matched, "t1"), (View(back).State, View(back).TripId));
    }

    [Fact]
    public void A_ping_that_leaves_out_the_origin_stays_on_the_same_trip()
    {
        var engine = EngineWithOneTrip(out _);
        var first = Eight.AddSeconds(10);
        Tick(engine, first, Ping(first, 100));
        var second = first.AddSeconds(60);

        var result = Tick(engine, second, Ping(second, 1100, origin: null));

        Assert.Equal("S1", Assert.Single(result.Passages).StopAtcoCode);
        Assert.Equal(0, result.Stats.ByOperator["OP"].Outcome(MatchOutcome.MatchedByLineTime));
        Assert.Equal(1100, View(result).DistanceAlongMeters!.Value, 1);
    }

    [Fact]
    public void A_bus_back_on_a_trip_it_lost_resumes_from_where_it_got_to_and_passes_no_stop_twice()
    {
        var engine = EngineWithOneTrip(out _);
        var passages = new List<StopPassage>();
        var t = Eight.AddSeconds(10);
        Tick(engine, t, Ping(t, 100));
        t = t.AddSeconds(120);
        passages.AddRange(Tick(engine, t, Ping(t, 2100)).Passages); // S1 and S2
        Tick(engine, t.AddSeconds(181)); // lost

        // Back 150 m behind where it got to (GPS error, or a seed on the wrong lap of a loop), then on past it.
        t = t.AddSeconds(200);
        var back = Tick(engine, t, Ping(t, 1950));
        passages.AddRange(back.Passages);
        t = t.AddSeconds(20);
        passages.AddRange(Tick(engine, t, Ping(t, 2200)).Passages);

        Assert.Equal(1, back.Stats.ByOperator["OP"].Outcome(MatchOutcome.Matched));
        Assert.Equal(2100, View(back).DistanceAlongMeters!.Value, 1);
        Assert.Equal(["S1", "S2"], passages.Select(p => p.StopAtcoCode));
    }

    [Fact]
    public void A_bus_at_the_end_of_its_trip_stays_matched_when_it_drives_off()
    {
        var engine = EngineWithOneTrip(out _);
        var t = Eight.AddMinutes(3);
        Tick(engine, t, Ping(t, 2990));
        t = t.AddSeconds(10);
        Tick(engine, t, Ping(t, 3000));

        TickResult? last = null;
        for (var i = 0; i < 8; i++)
        {
            t = t.AddSeconds(10);
            last = Tick(engine, t, Ping(t, 3000, north: 800 + i * 100));
        }

        Assert.Equal(TrackState.Matched, View(last!).State);
        Assert.Equal(0, last!.Stats.ByOperator["OP"].Unmatches);
    }

    [Fact]
    public void A_new_key_on_a_matched_vehicle_is_the_next_trip_and_rematches()
    {
        var pattern = MakePattern("p1", Straight, 0, 1, 2, 3);
        var net = Build([pattern], [MakeTrip("t1", pattern, 8 * 3600), MakeTrip("t2", pattern, 8 * 3600 + 1800)]);
        var engine = NewEngine(net);
        Tick(engine, Eight.AddSeconds(10), Ping(Eight.AddSeconds(10), 100));
        Tick(engine, Eight.AddSeconds(200), Ping(Eight.AddSeconds(200), 3000));

        var next = Eight.AddMinutes(30).AddSeconds(5);
        var result = Tick(engine, next, Ping(next, 0, aimed: Eight.AddMinutes(30)));

        var view = View(result);
        Assert.Equal("t2", view.TripId);
        Assert.Equal(TrackState.Matched, view.State);
        Assert.True(view.DistanceAlongMeters < 200);
        Assert.Equal(1, result.Stats.ByOperator["OP"].Outcome(MatchOutcome.Matched));
    }

    [Fact]
    public void A_trip_claimed_by_two_vehicles_stays_with_the_first_and_the_other_is_trip_taken()
    {
        var engine = EngineWithOneTrip(out _);
        var t = Eight.AddSeconds(10);

        var result = Tick(engine, t, Ping(t, 100, vehicle: "V1"), Ping(t, 120, vehicle: "V2"));

        Assert.Equal("t1", View(result, "V1").TripId);
        Assert.Equal(TrackState.Unmatched, View(result, "V2").State);
        var stats = result.Stats.ByOperator["OP"];
        Assert.Equal((1, 1), (stats.Outcome(MatchOutcome.Matched), stats.Outcome(MatchOutcome.TripTaken)));

        // It does not flap when the second vehicle pings again.
        t = t.AddSeconds(10);
        var again = Tick(engine, t, Ping(t, 200, vehicle: "V1"), Ping(t, 220, vehicle: "V2"));
        Assert.Equal("t1", View(again, "V1").TripId);
        Assert.Null(View(again, "V2").TripId);
        Assert.Equal(1, again.Stats.ByOperator["OP"].Outcome(MatchOutcome.TripTaken));
    }

    [Fact]
    public void A_stale_holder_does_not_keep_a_trip_from_the_vehicle_that_is_running_it()
    {
        var engine = EngineWithOneTrip(out _);
        var t = Eight.AddSeconds(10);
        Tick(engine, t, Ping(t, 100, vehicle: "V1"));
        Tick(engine, t.AddSeconds(125), Ping(t, 100, vehicle: "V1")); // a repeat: V1 is silent and goes stale

        var later = t.AddSeconds(130);
        var result = Tick(engine, later, Ping(later, 2000, vehicle: "V2"));

        Assert.Equal("t1", View(result, "V2").TripId);
        Assert.Null(View(result, "V1").TripId);
    }

    // --- Passages -------------------------------------------------------------------------------------------------

    [Fact]
    public void Stops_crossed_between_two_pings_get_passages_with_times_interpolated_by_distance()
    {
        var engine = EngineWithOneTrip(out _);
        var first = Eight.AddSeconds(10);
        Tick(engine, first, Ping(first, 100));
        var second = first.AddSeconds(100);

        var result = Tick(engine, second, Ping(second, 2100));

        // 100 m to 2100 m in 100 s: S1 (1000 m) after 45 s, S2 (2000 m) after 95 s.
        Assert.Equal(["S1", "S2"], result.Passages.Select(p => p.StopAtcoCode));
        Assert.Equal(first.AddSeconds(45), result.Passages[0].PassedAt, TimeSpan.FromMilliseconds(100));
        Assert.Equal(first.AddSeconds(95), result.Passages[1].PassedAt, TimeSpan.FromMilliseconds(100));
        Assert.All(result.Passages, p =>
        {
            Assert.Equal(Ref("t1"), p.Trip);
            Assert.Equal(new VehicleId("OP", "V1"), p.Vehicle);
            Assert.True(p.Interpolated);
        });
        Assert.Equal(2, result.Stats.ByOperator["OP"].Passages);
    }

    [Fact]
    public void A_passage_with_a_ping_within_30_metres_of_the_stop_is_not_interpolated()
    {
        var engine = EngineWithOneTrip(out _);
        var first = Eight.AddSeconds(10);
        Tick(engine, first, Ping(first, 100));
        var second = first.AddSeconds(40);

        var result = Tick(engine, second, Ping(second, 1020));

        var passage = Assert.Single(result.Passages);
        Assert.Equal("S1", passage.StopAtcoCode);
        Assert.False(passage.Interpolated);
    }

    [Fact]
    public void The_first_ping_after_a_match_emits_no_passages()
    {
        var engine = EngineWithOneTrip(out _);
        var t = Eight.AddSeconds(90);

        var result = Tick(engine, t, Ping(t, 1500));

        Assert.Empty(result.Passages);
        Assert.Equal(1500, View(result).DistanceAlongMeters!.Value, 1);
    }

    [Fact]
    public void A_stop_is_passed_once_however_the_bus_jitters_around_it()
    {
        var engine = EngineWithOneTrip(out _);
        var t = Eight.AddSeconds(50);
        Tick(engine, t, Ping(t, 900));
        var passages = new List<StopPassage>();
        foreach (var east in new[] { 1010.0, 990.0, 1015.0, 1100.0 })
        {
            t = t.AddSeconds(10);
            passages.AddRange(Tick(engine, t, Ping(t, east)).Passages);
        }

        Assert.Equal("S1", Assert.Single(passages).StopAtcoCode);
    }

    // --- Stale and lost -------------------------------------------------------------------------------------------

    [Fact]
    public void A_vehicle_goes_stale_after_120_seconds_lost_after_180_and_is_evicted_after_30_minutes()
    {
        var engine = EngineWithOneTrip(out _);
        var heard = Eight.AddSeconds(10);
        Tick(engine, heard, Ping(heard, 100));

        Assert.Equal(TrackState.Matched, View(Tick(engine, heard.AddSeconds(120))).State);
        Assert.Equal(TrackState.Stale, View(Tick(engine, heard.AddSeconds(121))).State);
        Assert.Equal("t1", View(Tick(engine, heard.AddSeconds(180))).TripId); // stale still holds its trip

        var lost = Tick(engine, heard.AddSeconds(181));
        Assert.Empty(lost.Snapshot.Vehicles); // a lost vehicle is not on the map
        Assert.Equal(1, engine.TrackCount);

        Tick(engine, heard.AddMinutes(30).AddSeconds(1));
        Assert.Equal(0, engine.TrackCount);
    }

    [Fact]
    public void A_ping_on_a_stale_track_resumes_the_same_trip_without_matching_again()
    {
        var engine = EngineWithOneTrip(out _);
        var heard = Eight.AddSeconds(10);
        Tick(engine, heard, Ping(heard, 100));
        Tick(engine, heard.AddSeconds(121));

        var back = heard.AddSeconds(125);
        var result = Tick(engine, back, Ping(back, 500));

        var view = View(result);
        Assert.Equal((TrackState.Matched, "t1"), (view.State, view.TripId));
        Assert.Equal(500, view.DistanceAlongMeters!.Value, 1);
        Assert.Equal(0, result.Stats.ByOperator["OP"].Outcome(MatchOutcome.Matched));
    }

    [Fact]
    public void A_lost_track_matches_again_on_its_next_ping()
    {
        var engine = EngineWithOneTrip(out _);
        var heard = Eight.AddSeconds(10);
        Tick(engine, heard, Ping(heard, 100));
        Tick(engine, heard.AddSeconds(181));

        var back = heard.AddMinutes(5);
        var result = Tick(engine, back, Ping(back, 1500));

        Assert.Equal((TrackState.Matched, "t1"), (View(result).State, View(result).TripId));
        Assert.Equal(1, result.Stats.ByOperator["OP"].Outcome(MatchOutcome.Matched));
    }

    // --- Counters -------------------------------------------------------------------------------------------------

    [Fact]
    public void Vehicle_counts_give_the_match_rate_over_fresh_vehicles_with_a_key()
    {
        var engine = EngineWithOneTrip(out _);
        var t = Eight.AddSeconds(10);

        var result = Tick(engine, t,
            Ping(t, 100, vehicle: "keyed-and-matched"),
            Ping(t, 200, vehicle: "keyed-but-wrong-line", line: "99"),
            Ping(t, 300, vehicle: "no-key", keyed: false));

        var stats = result.Stats.ByOperator["OP"];
        Assert.Equal((3, 3, 2, 1), (stats.Vehicles, stats.FreshVehicles, stats.KeyedVehicles, stats.MatchedVehicles));
        Assert.Equal(0.5, stats.MatchRate);
        Assert.Equal(1, stats.Outcome(MatchOutcome.NoTrip));
    }

    [Fact]
    public void Stats_from_several_ticks_add_up_and_the_newest_vehicle_counts_win()
    {
        var engine = EngineWithOneTrip(out _);
        var t = Eight.AddSeconds(10);
        var total = new MatchStats();

        total.Add(Tick(engine, t, Ping(t, 100)).Stats);
        t = t.AddSeconds(10);
        total.Add(Tick(engine, t, Ping(t, 200), Ping(t.AddSeconds(-30), 50, vehicle: "V2", keyed: false)).Stats);

        var stats = total.ByOperator["OP"];
        Assert.Equal(3, stats.FreshPings);
        Assert.Equal(2, stats.Vehicles);
    }

    [Fact]
    public void An_operator_whose_vehicles_are_all_lost_has_no_vehicles_in_the_summed_stats()
    {
        var engine = EngineWithOneTrip(out _);
        var t = Eight.AddSeconds(10);
        var total = new MatchStats();
        total.Add(Tick(engine, t, Ping(t, 100)).Stats);

        var lost = Tick(engine, t.AddSeconds(181));
        total.Add(lost.Stats);

        Assert.False(lost.Stats.ByOperator.ContainsKey("OP"));
        var stats = total.ByOperator["OP"];
        Assert.Equal((0, 0, 0, 0), (stats.Vehicles, stats.FreshVehicles, stats.KeyedVehicles, stats.MatchedVehicles));
        Assert.Null(stats.MatchRate);
        Assert.Equal(1, stats.FreshPings); // the counters still add up
    }
}
