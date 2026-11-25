using BusDepartureBoard.Bods.Gtfs;

namespace BusDepartureBoard.Bods.Tests.Gtfs;

public class StopTimeInterpolatorTests
{
    private const int Blank = -1;

    private static RawStopTime Row(string stop, int sequence, int arrival, int departure,
        bool canBoard = true, bool isTimepoint = true) =>
        new(stop, sequence, arrival, departure, canBoard, isTimepoint);

    [Fact]
    public void Rows_are_sorted_by_sequence()
    {
        var times = StopTimeInterpolator.Build([Row("C", 30, 300, 300), Row("A", 10, 100, 110), Row("B", 20, 200, 210)])!;

        Assert.Equal(["A", "B", "C"], times.Select(t => t.StopAtcoCode));
    }

    [Fact]
    public void A_trip_with_fewer_than_two_stops_or_no_times_is_dropped()
    {
        Assert.Null(StopTimeInterpolator.Build([Row("A", 1, 100, 100)]));
        Assert.Null(StopTimeInterpolator.Build([Row("A", 1, Blank, Blank), Row("B", 2, Blank, Blank)]));
    }

    [Fact]
    public void A_blank_arrival_or_departure_copies_the_other()
    {
        var times = StopTimeInterpolator.Build([Row("A", 1, Blank, 100), Row("B", 2, 200, Blank), Row("C", 3, 300, 300)])!;

        Assert.Equal((100, 100), (times[0].ArrivalSeconds, times[0].DepartureSeconds));
        Assert.Equal((200, 200), (times[1].ArrivalSeconds, times[1].DepartureSeconds));
        Assert.All(times, t => Assert.True(t.IsTimepoint));
    }

    [Fact]
    public void Stops_with_no_time_are_spread_evenly_between_their_neighbours_and_are_not_timepoints()
    {
        var times = StopTimeInterpolator.Build(
            [Row("A", 1, 0, 100), Row("B", 2, Blank, Blank), Row("C", 3, Blank, Blank), Row("D", 4, 400, 400)])!;

        // From A's departure (100) to D's arrival (400): thirds at 200 and 300.
        Assert.Equal(200, times[1].ArrivalSeconds);
        Assert.Equal(300, times[2].DepartureSeconds);
        Assert.False(times[1].IsTimepoint);
        Assert.False(times[2].IsTimepoint);
        Assert.True(times[0].IsTimepoint);
    }

    [Fact]
    public void Leading_and_trailing_blanks_copy_the_nearest_known_time()
    {
        var times = StopTimeInterpolator.Build(
            [Row("A", 1, Blank, Blank), Row("B", 2, 200, 210), Row("C", 3, 300, 310), Row("D", 4, Blank, Blank)])!;

        Assert.Equal(200, times[0].DepartureSeconds);
        Assert.Equal(310, times[3].ArrivalSeconds);
        Assert.False(times[0].IsTimepoint);
        Assert.False(times[3].IsTimepoint);
    }

    [Fact]
    public void A_timepoint_flag_from_the_feed_is_kept_only_for_known_times()
    {
        var times = StopTimeInterpolator.Build(
            [Row("A", 1, 0, 0), Row("B", 2, 100, 100, isTimepoint: false), Row("C", 3, 200, 200)])!;

        Assert.False(times[1].IsTimepoint);
    }

    [Fact]
    public void The_last_stop_and_stops_without_pickup_cannot_be_boarded()
    {
        var times = StopTimeInterpolator.Build(
            [Row("A", 1, 0, 0), Row("B", 2, 100, 100, canBoard: false), Row("C", 3, 200, 200), Row("D", 4, 300, 300)])!;

        Assert.Equal([true, false, true, false], times.Select(t => t.CanBoard));
    }
}

public class ServiceWindowTests
{
    private static readonly ServiceWindow Window = new(new DateOnly(2026, 11, 23));

    [Fact]
    public void The_window_is_the_day_before_the_day_and_the_day_after()
    {
        Assert.Equal([new DateOnly(2026, 11, 22), new DateOnly(2026, 11, 23), new DateOnly(2026, 11, 24)], Window.Dates);
    }

    [Fact]
    public void Every_trip_of_the_service_date_is_wanted()
    {
        Assert.True(Window.Wants(Window.Current, 3600, 7200));
        Assert.True(Window.Wants(Window.Current, 23 * 3600, 26 * 3600));
    }

    [Fact]
    public void The_previous_day_counts_only_for_trips_that_run_past_midnight()
    {
        Assert.False(Window.Wants(Window.Previous, 22 * 3600, 24 * 3600 - 1));
        Assert.True(Window.Wants(Window.Previous, 23 * 3600, 24 * 3600));
    }

    [Fact]
    public void The_next_day_counts_only_for_early_runs()
    {
        Assert.True(Window.Wants(Window.Next, 6 * 3600 - 1, 7 * 3600));
        Assert.False(Window.Wants(Window.Next, 6 * 3600, 7 * 3600));
    }
}
