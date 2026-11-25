using BusDepartureBoard.Domain;
using BusDepartureBoard.Engine.Prediction;
using BusDepartureBoard.Engine.Tracking;
using static BusDepartureBoard.Engine.Tests.TestNetwork;

namespace BusDepartureBoard.Engine.Tests.Prediction;

/// <summary><see cref="EtaPolicy"/>: the rules the engine applies whatever predictor is plugged in.</summary>
public class EtaPolicyTests
{
    private static readonly DateTimeOffset Scheduled = Eight;

    [Theory]
    [InlineData(60, EtaSource.Live, 0)] // a minute late: likely caught up, so the timetable time
    [InlineData(120, EtaSource.Inferred, 0)] // exactly the grace, inferred too
    [InlineData(121, EtaSource.Live, 121)] // past the grace: the real time
    [InlineData(-60, EtaSource.Live, -60)] // early stays early, or riders miss it
    [InlineData(60, EtaSource.Schedule, 60)] // a schedule-only time is never adjusted
    public void A_bus_up_to_two_minutes_late_is_shown_at_its_scheduled_time_and_an_early_bus_keeps_its_own(
        int lateSeconds, EtaSource source, int shownSeconds)
    {
        var shown = EtaPolicy.ShownTime(Scheduled, Scheduled.AddSeconds(lateSeconds), source, new PredictionOptions());

        Assert.Equal(Scheduled.AddSeconds(shownSeconds), shown);
    }

    [Fact]
    public void A_bus_counts_as_at_its_origin_within_the_terminus_radius_of_the_first_stop()
    {
        var pattern = MakePattern("p", Straight, 0, 1, 2, 3);
        var options = new PredictionOptions();

        Assert.True(EtaPolicy.IsAtOrigin(pattern, pattern.StopDistances[0] + options.AtTerminusMeters, options));
        Assert.False(EtaPolicy.IsAtOrigin(pattern, pattern.StopDistances[0] + options.AtTerminusMeters + 1, options));
    }

    [Fact]
    public void The_engine_shows_a_slightly_late_live_bus_at_its_timetable_time_but_keeps_the_prediction()
    {
        var engine = new Engine(
            StraightWithOneTrip(out _), new LineOriginTimeMatcher(), new ScheduleDelayPredictor(TimeZoneInfo.Utc),
            TimeZoneInfo.Utc);
        var now = Eight.AddSeconds(30);
        engine.Apply(new PingBatch(now, [Ping(now, 500)]), now);

        // Half a minute later the bus has not moved: 30 s behind the timetable.
        var later = now.AddSeconds(30);
        var result = engine.Apply(new PingBatch(later, [Ping(later, 500)]), later);

        var departure = result.Snapshot.DeparturesByStop["S1"].Single(d => d.TripId == "t1");
        Assert.Equal(Eight.AddSeconds(90), departure.Expected);
        Assert.Equal(Eight.AddMinutes(1), departure.Shown);
    }
}
