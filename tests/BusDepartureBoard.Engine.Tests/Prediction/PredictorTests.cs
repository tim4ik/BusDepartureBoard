using BusDepartureBoard.Domain;
using BusDepartureBoard.Engine.Prediction;
using static BusDepartureBoard.Engine.Tests.TestNetwork;

namespace BusDepartureBoard.Engine.Tests.Prediction;

/// <summary><see cref="ScheduleDelayPredictor"/> on the straight road: S0..S3 every kilometre, 08:00 to 08:03, S3 the last stop.</summary>
public class PredictorTests
{
    private static readonly Pattern Pattern = MakePattern("p1", Straight, 0, 1, 2, 3);
    private static readonly Trip Trip = MakeTrip("t1", Pattern, 8 * 3600);
    private static readonly Network Net = Build([Pattern], [Trip]);

    private static IReadOnlyList<StopEta> Predict(
        double meters, double delaySeconds, DateTimeOffset now, Trip? trip = null, DateTimeOffset? readyAt = null)
    {
        var predictor = new ScheduleDelayPredictor(TimeZoneInfo.Utc);
        var t = trip ?? Trip;
        var net = trip is null ? Net : Build([Pattern], [t]);
        return predictor.Predict(new TripProgress(t, meters, now, delaySeconds, 12, readyAt), net, now);
    }

    [Fact]
    public void A_bus_two_minutes_late_shifts_every_downstream_stop_by_two_minutes()
    {
        var etas = Predict(500, 120, Eight.AddSeconds(30));

        Assert.Equal(["S1", "S2"], etas.Select(e => e.StopAtcoCode));
        Assert.Equal([1, 2], etas.Select(e => e.StopIndex));
        Assert.Equal([Eight.AddMinutes(1), Eight.AddMinutes(2)], etas.Select(e => e.Scheduled));
        Assert.Equal([Eight.AddMinutes(3), Eight.AddMinutes(4)], etas.Select(e => e.Expected));
        Assert.All(etas, e => Assert.Equal((EtaSource.Live, (int?)12, (double?)null), (e.Source, e.SecondsSinceLastPing, e.UncertaintySeconds)));
    }

    [Fact]
    public void An_early_bus_keeps_its_early_time_until_the_first_timing_point_then_runs_to_schedule()
    {
        // S1 is not a timing point, S2 is: three minutes early, the bus passes S1 early and waits at S2.
        var times = Trip.StopTimes.ToArray();
        times[1] = times[1] with { IsTimepoint = false };
        var trip = Trip with { StopTimes = times };
        var now = Eight.AddSeconds(30).AddMinutes(-3);

        var etas = Predict(500, -180, now, trip);

        Assert.Equal(Eight.AddMinutes(-2), etas[0].Expected); // 08:01 - 3 min
        Assert.Equal(Eight.AddMinutes(2), etas[1].Expected); // on schedule at the timing point itself
    }

    [Fact]
    public void An_early_bus_that_is_at_a_timing_point_leaves_at_its_scheduled_departure()
    {
        var etas = Predict(1000, -180, Eight.AddSeconds(-120)); // standing at S1, all stops timing points

        Assert.Equal([Eight.AddMinutes(1), Eight.AddMinutes(2)], etas.Select(e => e.Expected));
    }

    [Fact]
    public void An_expected_time_is_never_earlier_than_now()
    {
        var etas = Predict(500, 0, Eight.AddMinutes(5));

        Assert.All(etas, e => Assert.Equal(Eight.AddMinutes(5), e.Expected));
    }

    [Fact]
    public void Stops_more_than_thirty_metres_behind_get_no_eta_but_the_stop_the_bus_stands_at_does()
    {
        Assert.Equal(["S2"], Predict(1500, 0, Eight).Select(e => e.StopAtcoCode));
        Assert.Equal(["S2"], Predict(1031, 0, Eight).Select(e => e.StopAtcoCode));
        Assert.Equal(["S1", "S2"], Predict(1029, 0, Eight).Select(e => e.StopAtcoCode));
        Assert.Equal(["S1", "S2"], Predict(1000, 0, Eight).Select(e => e.StopAtcoCode));
    }

    [Fact]
    public void Set_down_only_stops_and_the_last_stop_get_no_eta()
    {
        var times = Trip.StopTimes.ToArray();
        times[1] = times[1] with { CanBoard = false };
        var trip = Trip with { StopTimes = times };

        var etas = Predict(0, 0, Eight, trip);

        Assert.Equal(["S0", "S2"], etas.Select(e => e.StopAtcoCode)); // no S1 (set-down only), no S3 (the last stop)
    }

    [Theory]
    [InlineData(-601, false)]
    [InlineData(-600, true)]
    [InlineData(3600, true)]
    [InlineData(3601, false)]
    public void A_delay_beyond_the_believable_limits_gives_nothing(double delaySeconds, bool believable)
    {
        var etas = Predict(500, delaySeconds, Eight.AddHours(-2));

        Assert.Equal(believable, etas.Count > 0);
        Assert.Equal(believable, ScheduleDelayPredictor.IsBelievable(delaySeconds, new PredictionOptions()));
    }

    [Fact]
    public void Ready_at_holds_back_a_bus_standing_at_its_origin_and_shifts_the_stops_after_it()
    {
        var etas = Predict(0, 0, Eight.AddMinutes(1), readyAt: Eight.AddMinutes(5));

        Assert.Equal(["S0", "S1", "S2"], etas.Select(e => e.StopAtcoCode));
        Assert.Equal([Eight.AddMinutes(5), Eight.AddMinutes(6), Eight.AddMinutes(7)], etas.Select(e => e.Expected));
    }

    [Fact]
    public void Ready_at_does_nothing_once_the_bus_has_left_its_origin_or_is_already_late_enough()
    {
        var left = Predict(500, 0, Eight.AddSeconds(30), readyAt: Eight.AddMinutes(5));
        var later = Predict(0, 600, Eight.AddMinutes(1), readyAt: Eight.AddMinutes(5)); // ten minutes late already

        Assert.Equal(Eight.AddMinutes(1), left[0].Expected);
        Assert.Equal(Eight.AddMinutes(10), later[0].Expected);
    }

    [Fact]
    public void An_unknown_pattern_gives_nothing()
    {
        var predictor = new ScheduleDelayPredictor(TimeZoneInfo.Utc);

        Assert.Empty(predictor.Predict(new TripProgress(Trip, 0, Eight, 0), Network.Empty(Date), Eight));
    }
}
