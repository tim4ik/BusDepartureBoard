using BusDepartureBoard.Domain;
using BusDepartureBoard.Engine.Prediction;
using BusDepartureBoard.Engine.Tracking;
using static BusDepartureBoard.Engine.Tests.TestNetwork;

namespace BusDepartureBoard.Engine.Tests;

/// <summary>
/// The next trip of a bus waiting at a terminus. Trip A (line 1) runs east S0..S3 from 08:00 and ends at 3000 m at 08:03. Its
/// block continues with B (line 1), the road back west R0..R3, scheduled from <c>bDeparts</c>. Layover is two minutes.
/// </summary>
public class TerminusInferenceTests
{
    private static readonly Pattern East = MakePattern("east", Straight, 0, 1, 2, 3);
    private static readonly (double East, double North)[] West = [(3000, 0), (2000, 0), (1000, 0), (0, 0)];

    private sealed record Setup(Network Net, Engine Engine);

    private static Setup NewSetup(
        int bDeparts = 8 * 3600 + 300, PredictionOptions? options = null, bool linked = true, int cDeparts = 8 * 3600 + 8 * 60)
    {
        var back = MakePattern("west", West, ["R0", "R1", "R2", "R3"], [0, 1, 2, 3]);
        var other = MakePattern("other", West, ["X0", "X1", "X2", "X3"], [0, 1, 2, 3]);
        var net = Build(
            [East, back, other],
            [
                MakeTrip("A", East, 8 * 3600),
                MakeTrip("B", back, bDeparts, TravelDirection.Inbound),
                MakeTrip("C", other, cDeparts, TravelDirection.Inbound, line: "2"),
            ],
            nextInBlock: linked ? new Dictionary<TripRef, TripRef> { [Ref("A")] = Ref("B") } : null);
        var engine = new Engine(
            net, new LineOriginTimeMatcher(), new ScheduleDelayPredictor(TimeZoneInfo.Utc, options), TimeZoneInfo.Utc,
            new TrackingOptions(), options);
        return new Setup(net, engine);
    }

    private static TickResult Tick(Engine engine, DateTimeOffset now, params VehiclePing[] pings) =>
        engine.Apply(new PingBatch(now, pings), now);

    /// <summary>A ping of trip A at <paramref name="east"/> metres.</summary>
    private static VehiclePing OnA(DateTimeOffset at, double east, string vehicle = "V1") => Ping(at, east, vehicle: vehicle);

    /// <summary>A ping keyed on trip B (line 1, from R0, aimed 08:05) at the terminus.</summary>
    private static VehiclePing OnB(DateTimeOffset at, double east = 3000, string vehicle = "V1") =>
        Ping(at, east, bearing: 270, origin: "R0", aimed: Eight.AddMinutes(5), direction: TravelDirection.Inbound, vehicle: vehicle);

    /// <summary>A ping keyed on trip C (line 2, from X0, aimed 08:08) at the terminus.</summary>
    private static VehiclePing OnC(DateTimeOffset at, double east = 3000) =>
        Ping(at, east, bearing: 270, line: "2", origin: "X0", aimed: Eight.AddMinutes(8), direction: TravelDirection.Inbound);

    /// <summary>Drives the bus on A so that it is <paramref name="lateMinutes"/> behind and reaches the terminus 08:03 + late.</summary>
    private static DateTimeOffset DriveTo(Engine engine, int lateMinutes, string vehicle = "V1")
    {
        var start = Eight.AddMinutes(lateMinutes);
        Tick(engine, start, OnA(start, 0, vehicle));
        Tick(engine, start.AddMinutes(1), OnA(start.AddMinutes(1), 1000, vehicle));
        Tick(engine, start.AddMinutes(2), OnA(start.AddMinutes(2), 2000, vehicle));
        var arrived = start.AddMinutes(3);
        Tick(engine, arrived, OnA(arrived, 3000, vehicle));
        return arrived;
    }

    private static Departure? AtR0(TickResult result) =>
        result.Snapshot.DeparturesByStop.TryGetValue("R0", out var list) ? list.SingleOrDefault(d => d.TripId == "B") : null;

    [Fact]
    public void A_bus_arriving_late_makes_the_next_trip_inferred_at_arrival_plus_layover()
    {
        var s = NewSetup();
        var arrived = DriveTo(s.Engine, 4); // 08:07, four minutes late; B is scheduled 08:05

        var result = Tick(s.Engine, arrived.AddSeconds(30), OnA(arrived.AddSeconds(30), 3000));

        var b = AtR0(result)!;
        Assert.Equal(EtaSource.Inferred, b.Source);
        Assert.Equal(Eight.AddMinutes(5), b.Scheduled);
        Assert.Equal(arrived.AddMinutes(2), b.Expected); // 08:09
        Assert.Equal(Eight.AddMinutes(6 + 4), result.Snapshot.DeparturesByStop["R1"].Single(d => d.TripId == "B").Expected);
    }

    [Fact]
    public void A_bus_arriving_in_time_leaves_the_next_trip_scheduled()
    {
        var s = NewSetup(bDeparts: 8 * 3600 + 300);
        var arrived = DriveTo(s.Engine, 0); // 08:03; ready 08:05 = B's scheduled departure

        var result = Tick(s.Engine, arrived.AddSeconds(30), OnA(arrived.AddSeconds(30), 3000));

        var b = AtR0(result)!;
        Assert.Equal((EtaSource.Schedule, Eight.AddMinutes(5)), (b.Source, b.Expected));
    }

    [Fact]
    public void An_inferred_time_is_never_earlier_than_the_scheduled_one()
    {
        var s = NewSetup();
        var arrived = DriveTo(s.Engine, 3);

        var result = Tick(s.Engine, arrived, OnA(arrived.AddSeconds(1), 3000));

        foreach (var d in result.Snapshot.DeparturesByStop.Values.SelectMany(l => l).Where(d => d.Source == EtaSource.Inferred))
        {
            Assert.True(d.Expected >= d.Scheduled);
        }
    }

    [Fact]
    public void A_departure_inferred_without_a_block_link_does_not_happen()
    {
        var s = NewSetup(linked: false);
        var arrived = DriveTo(s.Engine, 4);

        var result = Tick(s.Engine, arrived.AddSeconds(30), OnA(arrived.AddSeconds(30), 3000));

        Assert.DoesNotContain(result.Snapshot.DeparturesByStop.Values.SelectMany(l => l), d => d.Source == EtaSource.Inferred);
    }

    [Fact]
    public void The_trip_goes_back_to_scheduled_when_the_key_switches_to_another_trip()
    {
        var s = NewSetup();
        var arrived = DriveTo(s.Engine, 4);
        Assert.Equal(EtaSource.Inferred, AtR0(Tick(s.Engine, arrived.AddSeconds(20), OnA(arrived.AddSeconds(20), 3000)))!.Source);

        var result = Tick(s.Engine, arrived.AddSeconds(40), OnC(arrived.AddSeconds(40)));

        Assert.DoesNotContain(result.Snapshot.DeparturesByStop.Values.SelectMany(l => l), d => d.Source == EtaSource.Inferred);
        Assert.Equal(1, result.Stats.ByOperator["OP"].InferenceRouteChange);
    }

    [Fact]
    public void A_key_switch_to_another_route_from_the_same_terminus_keeps_ready_at_for_the_new_trip()
    {
        // C is scheduled 08:08 but the bus, 4 min late, arrived at 08:07 and can leave at 08:09.
        var s = NewSetup();
        var arrived = DriveTo(s.Engine, 4);
        var at = arrived.AddSeconds(40); // 08:07:40

        var result = Tick(s.Engine, at, OnC(at));

        var c = result.Snapshot.DeparturesByStop["X0"].Single(d => d.TripId == "C");
        Assert.Equal(EtaSource.Live, c.Source);
        Assert.Equal(Eight.AddMinutes(9), c.Expected);
        Assert.Equal(Eight.AddMinutes(8), c.Scheduled);
    }

    [Fact]
    public void Ready_at_holds_when_the_stand_lies_a_little_along_the_next_trips_route()
    {
        // Four minutes late: arrived 08:07, ready 08:09. B's stand is 60 m along B from R0, beyond the passed-stop distance.
        var s = NewSetup();
        var arrived = DriveTo(s.Engine, 4);
        var at = arrived.AddSeconds(40);

        var result = Tick(s.Engine, at, OnB(at, east: 2940));

        var r1 = result.Snapshot.DeparturesByStop["R1"].Single(d => d.TripId == "B");
        Assert.Equal(EtaSource.Live, r1.Source);
        Assert.Equal(Eight.AddMinutes(6 + 4), r1.Expected); // R1 is 08:06, shifted by the four minutes B leaves late
    }

    [Fact]
    public void An_operator_switched_off_gets_no_inference_but_still_gets_ready_at_after_the_switch()
    {
        var s = NewSetup(options: new PredictionOptions { InferNextTripOperators = ["SOMEONE_ELSE"] });
        var arrived = DriveTo(s.Engine, 4);

        var waiting = Tick(s.Engine, arrived.AddSeconds(20), OnA(arrived.AddSeconds(20), 3000));
        var switched = Tick(s.Engine, arrived.AddSeconds(40), OnC(arrived.AddSeconds(40)));

        Assert.DoesNotContain(waiting.Snapshot.DeparturesByStop.Values.SelectMany(l => l), d => d.Source == EtaSource.Inferred);
        Assert.Equal(Eight.AddMinutes(9), switched.Snapshot.DeparturesByStop["X0"].Single(d => d.TripId == "C").Expected);
    }

    [Fact]
    public void A_key_switch_to_B_gives_a_live_B_that_does_not_depart_earlier_than_the_inferred_time()
    {
        var s = NewSetup();
        var arrived = DriveTo(s.Engine, 4);
        var inferred = AtR0(Tick(s.Engine, arrived.AddSeconds(20), OnA(arrived.AddSeconds(20), 3000)))!;

        var result = Tick(s.Engine, arrived.AddSeconds(40), OnB(arrived.AddSeconds(40)));

        var live = AtR0(result)!;
        Assert.Equal(EtaSource.Live, live.Source);
        Assert.True(live.Expected >= inferred.Expected, $"{live.Expected} < {inferred.Expected}");
        Assert.Equal(1, result.Stats.ByOperator["OP"].InferenceConfirmed);
    }

    [Fact]
    public void The_trip_goes_back_to_scheduled_when_the_bus_drives_away_without_switching()
    {
        var s = NewSetup();
        var arrived = DriveTo(s.Engine, 4);
        Tick(s.Engine, arrived.AddSeconds(20), OnA(arrived.AddSeconds(20), 3000));

        var result = Tick(s.Engine, arrived.AddSeconds(50), OnA(arrived.AddSeconds(50), 3400));

        Assert.DoesNotContain(result.Snapshot.DeparturesByStop.Values.SelectMany(l => l), d => d.Source == EtaSource.Inferred);
        Assert.Equal(1, result.Stats.ByOperator["OP"].InferenceDepot);
    }

    [Fact]
    public void The_trip_goes_back_to_scheduled_when_the_vehicle_goes_stale()
    {
        var s = NewSetup();
        var arrived = DriveTo(s.Engine, 4);
        Tick(s.Engine, arrived.AddSeconds(20), OnA(arrived.AddSeconds(20), 3000));

        var result = Tick(s.Engine, arrived.AddSeconds(20 + 130));

        Assert.DoesNotContain(result.Snapshot.DeparturesByStop.Values.SelectMany(l => l), d => d.Source == EtaSource.Inferred);
        Assert.Equal(1, result.Stats.ByOperator["OP"].InferenceLost);
    }

    [Fact]
    public void The_trip_goes_back_to_scheduled_when_another_vehicle_is_matched_to_it_and_the_inference_never_blocks_that_match()
    {
        var s = NewSetup();
        var arrived = DriveTo(s.Engine, 4);
        Assert.Equal(EtaSource.Inferred, AtR0(Tick(s.Engine, arrived.AddSeconds(20), OnA(arrived.AddSeconds(20), 3000)))!.Source);

        var result = Tick(s.Engine, arrived.AddSeconds(40),
            OnA(arrived.AddSeconds(40), 3000), OnB(arrived.AddSeconds(40), vehicle: "V2"));

        Assert.Equal(EtaSource.Live, AtR0(result)!.Source);
        Assert.Equal(1, result.Stats.ByOperator["OP"].InferenceTaken);
        Assert.Equal(0, result.Stats.ByOperator["OP"].Outcome(MatchOutcome.TripTaken));
    }

    [Fact]
    public void The_trip_goes_back_to_scheduled_five_minutes_after_it_should_have_left_with_no_switch()
    {
        var s = NewSetup();
        var arrived = DriveTo(s.Engine, 4); // ready 08:09
        var at = Eight.AddMinutes(9).AddSeconds(-20);
        Assert.Equal(EtaSource.Inferred, AtR0(Tick(s.Engine, at, OnA(at, 3000)))!.Source);

        var late = Eight.AddMinutes(14).AddSeconds(10);
        var result = Tick(s.Engine, late, OnA(late, 3000));

        Assert.DoesNotContain(result.Snapshot.DeparturesByStop.Values.SelectMany(l => l), d => d.Source == EtaSource.Inferred);
        Assert.Equal(1, result.Stats.ByOperator["OP"].InferenceExpired);
    }

    [Fact]
    public void An_implied_delay_over_twenty_minutes_is_not_believed()
    {
        var s = NewSetup();
        var arrived = DriveTo(s.Engine, 27); // arrives 08:30; ready 08:32, 27 minutes after B's 08:05

        var result = Tick(s.Engine, arrived.AddSeconds(20), OnA(arrived.AddSeconds(20), 3000));

        Assert.DoesNotContain(result.Snapshot.DeparturesByStop.Values.SelectMany(l => l), d => d.Source == EtaSource.Inferred);
    }

    [Fact]
    public void An_inference_emits_no_passages_and_holds_no_trip()
    {
        var s = NewSetup();
        var arrived = DriveTo(s.Engine, 4);

        var result = Tick(s.Engine, arrived.AddSeconds(20), OnA(arrived.AddSeconds(20), 3000));

        Assert.Empty(result.Passages);
        Assert.Equal(EtaSource.Inferred, AtR0(result)!.Source);
        // A vehicle on B's key matches it at once, as if nothing had been inferred.
        var other = Tick(s.Engine, arrived.AddSeconds(40), OnB(arrived.AddSeconds(40), vehicle: "V2"));
        Assert.Equal(0, other.Stats.ByOperator["OP"].Outcome(MatchOutcome.TripTaken));
        Assert.Equal(1, other.Stats.ByOperator["OP"].Outcome(MatchOutcome.Matched));
    }
}
