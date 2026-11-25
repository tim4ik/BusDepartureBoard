using BusDepartureBoard.Domain;
using BusDepartureBoard.Engine.Prediction;
using BusDepartureBoard.Engine.Tracking;
using static BusDepartureBoard.Engine.Tests.TestNetwork;

namespace BusDepartureBoard.Engine.Tests.Tracking;

/// <summary><see cref="Schedule"/>: the timetable as a function of distance and its inverse. The straight road runs 1000 m a minute from 08:00.</summary>
public class ScheduleTests
{
    private static readonly Pattern Pattern = MakePattern("p1", Straight, 0, 1, 2, 3);
    private static readonly Trip Trip = MakeTrip("t1", Pattern, 8 * 3600);

    private static DateTimeOffset TimeAt(Trip trip, Pattern pattern, double meters, DateTimeOffset at) =>
        Schedule.TimeAt(trip, pattern, meters, at, TimeZoneInfo.Utc, new PredictionOptions().PassedStopMeters);

    [Fact]
    public void Between_stops_the_time_is_linear()
    {
        Assert.Equal(Eight.AddSeconds(30), TimeAt(Trip, Pattern, 500, Eight.AddMinutes(30)));
        Assert.Equal(Eight.AddSeconds(135), TimeAt(Trip, Pattern, 2250, Eight));
        Assert.Equal(Eight.AddSeconds(90), TimeAt(Trip, Pattern, 1500, Eight.AddDays(1))); // the ping's time does not matter here
    }

    [Fact]
    public void A_bus_dwelling_at_a_stop_inside_its_scheduled_dwell_is_on_time()
    {
        // Arrives 08:01, leaves 08:03.
        var times = Trip.StopTimes.ToArray();
        times[1] = times[1] with { ArrivalSeconds = 8 * 3600 + 60, DepartureSeconds = 8 * 3600 + 180 };
        var dwell = Trip with { StopTimes = times };

        var at = Eight.AddMinutes(2);
        Assert.Equal(at, TimeAt(dwell, Pattern, 1000, at));
        Assert.Equal(at, TimeAt(dwell, Pattern, 1020, at)); // within 30 m still counts as at the stop

        // Before the arrival it clamps to the arrival (early), after the departure to the departure (late).
        Assert.Equal(Eight.AddMinutes(1), TimeAt(dwell, Pattern, 1000, Eight.AddSeconds(30)));
        Assert.Equal(Eight.AddMinutes(3), TimeAt(dwell, Pattern, 1000, Eight.AddMinutes(4)));
    }

    [Fact]
    public void The_ends_clamp_to_the_first_departure_and_the_last_arrival()
    {
        Assert.Equal(Eight, TimeAt(Trip, Pattern, -100, Eight.AddHours(1)));
        Assert.Equal(Eight.AddMinutes(3), TimeAt(Trip, Pattern, 3100, Eight));
        Assert.Equal(Eight.AddMinutes(3), TimeAt(Trip, Pattern, 99_999, Eight));
    }

    [Theory]
    [InlineData(30)]
    [InlineData(90)]
    [InlineData(135)]
    public void It_inverts_the_scheduled_distance_away_from_stops(int secondsAfterEight)
    {
        var at = Eight.AddSeconds(secondsAfterEight);

        var meters = Schedule.DistanceAt(Trip, Pattern, at, TimeZoneInfo.Utc);

        Assert.Equal(at, TimeAt(Trip, Pattern, meters, Eight));
    }

    [Fact]
    public void Two_stops_at_the_same_point_leave_a_zero_length_segment_that_is_skipped()
    {
        var doubled = MakePattern("dup", Straight, 0, 1, 1, 2);
        var trip = MakeTrip("t", doubled, 8 * 3600);

        Assert.Equal([0, 1000, 1000, 2000], doubled.StopDistances.Select(d => Math.Round(d)));
        Assert.Equal(Eight.AddSeconds(90), TimeAt(trip, doubled, 1500, Eight));
    }

    [Fact]
    public void Scheduled_distance_on_the_progress_tracker_is_the_same_function()
    {
        var at = Eight.AddSeconds(100);

        Assert.Equal(
            Schedule.DistanceAt(Trip, Pattern, at, TimeZoneInfo.Utc),
            ProgressTracker.ScheduledDistance(Trip, Pattern, at, TimeZoneInfo.Utc));
    }
}
