using BusDepartureBoard.Domain;
using BusDepartureBoard.Engine.Prediction;
using BusDepartureBoard.Engine.Tracking;
using static BusDepartureBoard.Engine.Tests.TestNetwork;

namespace BusDepartureBoard.Engine.Tests;

/// <summary>Engine tick steps 5-6: live ETAs, passed stops and the board of every scope stop.</summary>
public class EngineBoardTests
{
    private static Engine NewEngine(Network net, PredictionOptions? prediction = null) =>
        new(net, new LineOriginTimeMatcher(), new ScheduleDelayPredictor(TimeZoneInfo.Utc, prediction), new TrackingOptions(),
            TimeZoneInfo.Utc, prediction);

    private static TickResult Tick(Engine engine, DateTimeOffset now, params VehiclePing[] pings) =>
        engine.Apply(new PingBatch(now, pings), now);

    private static IReadOnlyList<Departure> Board(TickResult result, string stop) =>
        result.Snapshot.DeparturesByStop.TryGetValue(stop, out var list) ? list : [];

    private static Departure? Find(TickResult result, string stop, string tripId) =>
        Board(result, stop).SingleOrDefault(d => d.TripId == tripId);

    [Fact]
    public void An_unmatched_trip_shows_as_scheduled()
    {
        var engine = NewEngine(StraightWithOneTrip(out _));

        var result = Tick(engine, Eight.AddMinutes(-1));

        var first = Assert.Single(Board(result, "S0"));
        Assert.Equal((EtaSource.Schedule, Eight, Eight), (first.Source, first.Scheduled, first.Expected));
        Assert.Equal(["S1", "S2"], result.Snapshot.DeparturesByStop.Keys.Where(k => k != "S0").Order()); // not the last stop
    }

    [Fact]
    public void A_matched_trips_departures_are_live_and_move_when_a_later_ping_changes_the_delay()
    {
        var engine = NewEngine(StraightWithOneTrip(out _));
        var now = Eight.AddSeconds(30);

        var onTime = Tick(engine, now, Ping(now, 500));
        var late = Tick(engine, now.AddSeconds(30), Ping(now.AddSeconds(30), 500));

        var live = Find(onTime, "S1", "t1")!;
        Assert.Equal((EtaSource.Live, Eight.AddMinutes(1), Eight.AddMinutes(1)), (live.Source, live.Scheduled, live.Expected));
        // The bus has not moved in the next 30 s: it is now half a minute behind where the timetable has it.
        Assert.Equal(Eight.AddSeconds(90), Find(late, "S1", "t1")!.Expected);
        Assert.Equal(30, Assert.Single(late.Snapshot.Vehicles).DelaySeconds!.Value, 1);
        Assert.Equal(1, late.Snapshot.LiveTrips);
        Assert.Equal(1, late.Stats.ByOperator["OP"].LiveTrips);
    }

    [Fact]
    public void A_live_trip_is_not_also_listed_as_scheduled()
    {
        var engine = NewEngine(StraightWithOneTrip(out _));
        var now = Eight.AddSeconds(-30);

        var result = Tick(engine, now, Ping(now, 500));

        Assert.Single(Board(result, "S1"));
        Assert.Equal(EtaSource.Live, Board(result, "S1")[0].Source);
    }

    [Fact]
    public void A_trip_leaves_a_stops_board_once_the_bus_is_thirty_metres_past_it_and_does_not_return_when_the_bus_goes_stale()
    {
        // Five minutes early: the bus passes S1 at 07:56, five minutes before the timetable says 08:01.
        var engine = NewEngine(StraightWithOneTrip(out _));
        var start = Eight.AddMinutes(-4);
        Tick(engine, start, Ping(start, 500));

        var standing = Tick(engine, start.AddSeconds(20), Ping(start.AddSeconds(20), 1010));
        Assert.Equal(EtaSource.Live, Find(standing, "S1", "t1")!.Source); // within 30 m: still due

        var past = Tick(engine, start.AddSeconds(40), Ping(start.AddSeconds(40), 1040));
        Assert.Null(Find(past, "S1", "t1"));
        Assert.Equal(EtaSource.Live, Find(past, "S2", "t1")!.Source);

        // Stale: no pings for more than 120 s. The trip falls back to the timetable, but never at a stop already passed.
        var stale = Tick(engine, start.AddSeconds(40 + 130));
        Assert.Equal(0, stale.Snapshot.LiveTrips);
        Assert.Null(Find(stale, "S1", "t1"));
        var back = Find(stale, "S2", "t1")!;
        Assert.Equal((EtaSource.Schedule, Eight.AddMinutes(2)), (back.Source, back.Expected));
    }

    [Fact]
    public void A_stale_vehicle_leaves_the_live_column_at_once()
    {
        var engine = NewEngine(StraightWithOneTrip(out _));
        var now = Eight.AddSeconds(-60);
        Tick(engine, now, Ping(now, 500));

        var stale = Tick(engine, now.AddSeconds(125));

        Assert.Equal(TrackState.Stale, Assert.Single(stale.Snapshot.Vehicles).State);
        Assert.DoesNotContain(stale.Snapshot.DeparturesByStop.Values.SelectMany(l => l), d => d.Source == EtaSource.Live);
    }

    [Fact]
    public void A_late_live_bus_whose_scheduled_time_is_already_past_still_shows()
    {
        var engine = NewEngine(StraightWithOneTrip(out _));
        var now = Eight.AddMinutes(5);

        // 3.5 minutes behind the timetable at 1500 m.
        var result = Tick(engine, now, Ping(now, 1500));

        var departure = Find(result, "S2", "t1")!;
        Assert.Equal((EtaSource.Live, Eight.AddMinutes(2), Eight.AddSeconds(5 * 60 + 30)), (departure.Source, departure.Scheduled, departure.Expected));
        Assert.Equal(3.5 * 60, result.Snapshot.Vehicles.Single().DelaySeconds!.Value, 1);
    }

    [Fact]
    public void A_delay_too_big_to_believe_leaves_the_trip_scheduled_and_is_counted()
    {
        var engine = NewEngine(StraightWithOneTrip(out _));
        var now = Eight.AddHours(2); // two hours behind the timetable: a wrong match, not a real bus

        var result = Tick(engine, now, Ping(now, 500));

        Assert.Equal(1, result.Stats.ByOperator["OP"].ImplausibleDelays);
        Assert.Equal(0, result.Snapshot.LiveTrips);
        Assert.DoesNotContain(result.Snapshot.DeparturesByStop.Values.SelectMany(l => l), d => d.Source == EtaSource.Live);
    }

    [Fact]
    public void Departures_beyond_the_horizon_are_left_out_and_boards_are_ordered_by_expected_time_then_trip_id()
    {
        var pattern = MakePattern("p1", Straight, 0, 1, 2, 3);
        var net = Build([pattern],
        [
            MakeTrip("tb", pattern, 8 * 3600 + 600),
            MakeTrip("tz", pattern, 8 * 3600 + 300),
            MakeTrip("ta", pattern, 8 * 3600 + 600),
            MakeTrip("far", pattern, 9 * 3600 + 1),
        ]);
        var engine = NewEngine(net);

        var result = Tick(engine, Eight);

        Assert.Equal(["tz", "ta", "tb"], Board(result, "S0").Select(d => d.TripId));
    }

    [Fact]
    public void Stops_with_no_departure_are_left_out_of_the_snapshot()
    {
        var engine = NewEngine(StraightWithOneTrip(out _));

        var result = Tick(engine, Eight.AddHours(3));

        Assert.Empty(result.Snapshot.DeparturesByStop);
    }

    [Fact]
    public void A_loop_trip_calling_at_one_stop_twice_shows_the_call_still_to_come()
    {
        // A at 0 m and again at 3000 m, with B at 1000 and C at 2000.
        var pattern = MakePattern("loop", Loop, ["A", "B", "C", "A", "Z"], [0, 1, 2, 3, 4]);
        var trip = MakeTrip("t1", pattern, 8 * 3600);
        var engine = NewEngine(Build([pattern], [trip]));
        var now = Eight.AddSeconds(90);

        // 1500 m along: half way from B to C, so the first call at A is behind and the second is ahead.
        var result = Tick(engine, now, Ping(now, 1000, 500, bearing: 0, origin: "A"));

        var departure = Assert.Single(Board(result, "A"));
        Assert.Equal(EtaSource.Live, departure.Source);
        Assert.Equal(Eight.AddMinutes(3).ToUnixTimeSeconds(), departure.Expected.ToUnixTimeSeconds());
    }

    [Fact]
    public void A_route_that_calls_at_the_same_stop_twice_shows_both_calls_before_the_bus_starts()
    {
        var pattern = MakePattern("loop", Loop, ["A", "B", "C", "A", "Z"], [0, 1, 2, 3, 4]);
        var engine = NewEngine(Build([pattern], [MakeTrip("t1", pattern, 8 * 3600)]));

        var result = Tick(engine, Eight.AddMinutes(-1));

        Assert.Equal([Eight, Eight.AddMinutes(3)], Board(result, "A").Select(d => d.Expected));
    }

    [Fact]
    public void The_vehicle_view_carries_the_delay_only_for_a_live_trip()
    {
        var engine = NewEngine(StraightWithOneTrip(out _));
        var now = Eight.AddSeconds(90);

        var result = Tick(engine, now, Ping(now, 1000), Ping(now, 500, vehicle: "V2", keyed: false));

        Assert.Equal(30, result.Snapshot.Vehicles.Single(v => v.Vehicle.VehicleRef == "V1").DelaySeconds!.Value, 1);
        Assert.Null(result.Snapshot.Vehicles.Single(v => v.Vehicle.VehicleRef == "V2").DelaySeconds);
    }

    [Fact]
    public void Switching_the_network_forgets_the_passed_stops()
    {
        var net = StraightWithOneTrip(out _);
        var engine = NewEngine(net);
        var start = Eight.AddMinutes(-4);
        Tick(engine, start, Ping(start, 500));
        Tick(engine, start.AddSeconds(20), Ping(start.AddSeconds(20), 1040)); // advanced past S1
        Assert.Null(Find(Tick(engine, start.AddSeconds(150)), "S1", "t1"));

        engine.SetNetwork(net);

        Assert.NotNull(Find(Tick(engine, start.AddSeconds(160)), "S1", "t1"));
    }

    [Fact]
    public void A_seed_alone_takes_no_stop_off_the_board()
    {
        // First seen 1500 m along, then stale before it moves: the seed was only a guess of where the bus is.
        var engine = NewEngine(StraightWithOneTrip(out _));
        var t = Eight.AddMinutes(-4);
        Tick(engine, t, Ping(t, 1500));

        var stale = Tick(engine, t.AddSeconds(130));

        Assert.Equal(EtaSource.Schedule, Find(stale, "S1", "t1")!.Source);
    }

    [Fact]
    public void A_bus_with_an_implausible_delay_takes_no_stop_off_the_board()
    {
        // Fifteen minutes early and moving: a wrong match. The trip shows schedule-only, at every stop.
        var engine = NewEngine(StraightWithOneTrip(out _));
        var t = Eight.AddMinutes(-15);
        Tick(engine, t, Ping(t, 500));

        var moved = Tick(engine, t.AddSeconds(30), Ping(t.AddSeconds(30), 1500));

        Assert.Equal(0, moved.Snapshot.LiveTrips);
        Assert.Equal(EtaSource.Schedule, Find(moved, "S1", "t1")!.Source);
    }

    [Fact]
    public void A_track_let_go_of_for_running_off_the_route_takes_no_stop_off_the_board()
    {
        var engine = NewEngine(StraightWithOneTrip(out _));
        var t = Eight.AddMinutes(-4);
        Tick(engine, t, Ping(t, 500));
        var advanced = Tick(engine, t.AddSeconds(20), Ping(t.AddSeconds(20), 1040));
        Assert.Null(Find(advanced, "S1", "t1"));

        TickResult result = advanced;
        for (var i = 1; i <= new TrackingOptions().OffRoutePingsToUnmatch; i++)
        {
            var at = t.AddSeconds(20 + 10 * i);
            result = Tick(engine, at, Ping(at, 1040, north: 1000)); // a kilometre off the road
        }

        Assert.Equal(TrackState.OffRoute, Assert.Single(result.Snapshot.Vehicles).State);
        Assert.Equal(EtaSource.Schedule, Find(result, "S1", "t1")!.Source);
    }

    [Fact]
    public void A_bus_on_its_stand_long_before_departure_is_live_and_on_time()
    {
        var engine = NewEngine(StraightWithOneTrip(out _));
        var now = Eight.AddMinutes(-15);

        var result = Tick(engine, now, Ping(now, 0));

        Assert.Equal(0, result.Stats.ByOperator["OP"].ImplausibleDelays);
        Assert.Equal(1, result.Snapshot.LiveTrips);
        var first = Find(result, "S0", "t1")!;
        Assert.Equal((EtaSource.Live, Eight), (first.Source, first.Expected));
        Assert.Equal(0, Assert.Single(result.Snapshot.Vehicles).DelaySeconds!.Value, 1);
    }

    [Fact]
    public void Each_departure_carries_the_index_of_its_call()
    {
        var pattern = MakePattern("loop", Loop, ["A", "B", "C", "A", "Z"], [0, 1, 2, 3, 4]);
        var engine = NewEngine(Build([pattern], [MakeTrip("t1", pattern, 8 * 3600)]));

        var result = Tick(engine, Eight.AddMinutes(-1));

        Assert.Equal([0, 3], Board(result, "A").Select(d => d.StopIndex));
    }

    // --- Step 0: the resume floor ---------------------------------------------------------------------------------

    [Fact]
    public void A_seed_does_not_set_the_floor_a_later_match_of_the_same_trip_must_clear()
    {
        var engine = NewEngine(StraightWithOneTrip(out _));
        var t = Eight.AddSeconds(90);
        Tick(engine, t, Ping(t, 1500)); // first seen part way along: a seed, not an advance

        // The key moves on to something nothing matches, then comes back to the first trip.
        Tick(engine, t.AddSeconds(30), Ping(t.AddSeconds(30), 1500, line: "99", origin: "X9"));
        var back = Tick(engine, t.AddSeconds(60), Ping(t.AddSeconds(60), 600));

        Assert.Equal(600, Assert.Single(back.Snapshot.Vehicles).DistanceAlongMeters!.Value, 1);
    }

    [Fact]
    public void A_distance_a_trip_really_advanced_to_is_still_the_floor_of_a_later_match()
    {
        var engine = NewEngine(StraightWithOneTrip(out _));
        var t = Eight.AddSeconds(30);
        Tick(engine, t, Ping(t, 500));
        Tick(engine, t.AddSeconds(30), Ping(t.AddSeconds(30), 1000)); // advanced

        Tick(engine, t.AddSeconds(60), Ping(t.AddSeconds(60), 1000, line: "99", origin: "X9"));
        var back = Tick(engine, t.AddSeconds(90), Ping(t.AddSeconds(90), 600));

        var view = Assert.Single(back.Snapshot.Vehicles);
        Assert.True(view.DistanceAlongMeters >= 999.9, $"{view.State} {view.DistanceAlongMeters}");
    }

    [Fact]
    public void The_seed_uses_the_pings_bearing_to_pick_the_leg_of_a_route_that_doubles_back()
    {
        // Out 2000 m east and back again: the point 1000 m east is on both legs.
        var pattern = MakePattern("oab", [(0, 0), (2000, 0), (0, 0)], 0, 1, 2);
        var trip = MakeTrip("t", pattern, 8 * 3600);
        var (lat, lon) = At(1000);
        var at = Eight.AddMinutes(2); // the timetable has the bus at the far end, between the two legs

        ProgressStep Seed(double bearing) => ProgressTracker.Seed(
            trip, pattern, new VehiclePing(new VehicleId("OP", "V1"), at, lat, lon, bearing, "1", null, null, null, null, null, null),
            TimeZoneInfo.Utc, new TrackingOptions());

        Assert.Equal(1000, Seed(90).DistanceAlongMeters, 1); // heading east: outward
        Assert.Equal(3000, Seed(270).DistanceAlongMeters, 1); // heading west: coming back
    }
}
