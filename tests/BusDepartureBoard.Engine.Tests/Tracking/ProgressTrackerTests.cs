using BusDepartureBoard.Domain;
using BusDepartureBoard.Engine.Tracking;
using static BusDepartureBoard.Engine.Tests.TestNetwork;

namespace BusDepartureBoard.Engine.Tests.Tracking;

public class ProgressTrackerTests
{
    private static readonly TrackingOptions Options = new();
    private static readonly TimeZoneInfo Utc = TimeZoneInfo.Utc;

    private static readonly Pattern Road = MakePattern("p1", Straight, 0, 1, 2, 3);
    private static readonly Trip RoadTrip = MakeTrip("t1", Road, 8 * 3600);

    [Fact]
    public void The_scheduled_distance_is_interpolated_between_stops_and_clamped_at_both_ends()
    {
        Assert.Equal(0, ProgressTracker.ScheduledDistance(RoadTrip, Road, Eight.AddMinutes(-5), Utc));
        Assert.Equal(500, ProgressTracker.ScheduledDistance(RoadTrip, Road, Eight.AddSeconds(30), Utc), 1);
        Assert.Equal(1000, ProgressTracker.ScheduledDistance(RoadTrip, Road, Eight.AddSeconds(60), Utc), 1);
        Assert.Equal(3000, ProgressTracker.ScheduledDistance(RoadTrip, Road, Eight.AddMinutes(30), Utc), 1);
    }

    [Fact]
    public void Seeding_projects_near_the_scheduled_distance()
    {
        var step = ProgressTracker.Seed(RoadTrip, Road, Ping(Eight.AddSeconds(30), 520), Utc, Options);

        Assert.Equal(ProgressKind.Seeded, step.Kind);
        Assert.Equal(520, step.DistanceAlongMeters, 1);
    }

    [Fact]
    public void Seeding_falls_back_to_the_whole_line_when_the_bus_is_far_from_its_schedule()
    {
        // Scheduled at the start but 8 km along: outside the 3 km seed window, so the whole line is searched.
        var pattern = MakePattern("long", [(0, 0), (10_000, 0)], 0, 1);
        var trip = MakeTrip("long-trip", pattern, 8 * 3600);

        var step = ProgressTracker.Seed(trip, pattern, Ping(Eight, 8000), Utc, Options);

        Assert.Equal(8000, step.DistanceAlongMeters, 1);
    }

    [Fact]
    public void Seeding_picks_the_end_of_a_circular_route_that_starts_where_it_ends()
    {
        var loop = MakePattern("loop", Loop, 0, 2, 4);
        var trip = MakeTrip("loop-trip", loop, 8 * 3600);
        Assert.Equal([0, 2000, 4000], loop.StopDistances.Select(d => Math.Round(d)));

        // Both pings are at the same corner, 234 s and 5 s into a 240 s trip.
        var atTheEnd = ProgressTracker.Seed(trip, loop, Ping(Eight.AddSeconds(234), 0), Utc, Options);
        var atTheStart = ProgressTracker.Seed(trip, loop, Ping(Eight.AddSeconds(5), 0), Utc, Options);

        Assert.Equal(4000, atTheEnd.DistanceAlongMeters, 1);
        Assert.Equal(0, atTheStart.DistanceAlongMeters, 1);
    }

    [Fact]
    public void Seeding_with_a_bearing_that_only_fits_a_far_segment_still_uses_the_timetable_window()
    {
        var loop = MakePattern("loop", Loop, 0, 2, 4);
        var trip = MakeTrip("loop-trip", loop, 8 * 3600);

        // 10 m north of the start corner, 5 s into the trip: on the last leg (3990 m) and 10 m from the first (0 m). Heading
        // north-west, only legs about a kilometre away fit the bearing. The timetable says the start, not the end.
        var step = ProgressTracker.Seed(trip, loop, Ping(Eight.AddSeconds(5), 0, north: 10, bearing: 315), Utc, Options);

        Assert.Equal(0, step.DistanceAlongMeters, 1);
        Assert.True(step.OffsetMeters <= Options.OffRouteMeters, $"{step.OffsetMeters}");
    }

    [Fact]
    public void A_ping_further_along_moves_the_distance_forward()
    {
        var step = ProgressTracker.Advance(500, 30, Ping(Eight, 700), Road, Options);

        Assert.Equal(ProgressKind.Advanced, step.Kind);
        Assert.Equal(700, step.DistanceAlongMeters, 1);
        Assert.Equal(0, step.OffsetMeters, 1);
    }

    [Fact]
    public void The_forward_window_grows_with_the_time_between_pings()
    {
        // 1500 m from the last distance: 25 m/s × 10 s + 100 m = 350 m is too short, 25 × 60 + 100 = 1600 m is enough.
        var tooSoon = ProgressTracker.Advance(0, 10, Ping(Eight, 1500), Road, Options);
        var later = ProgressTracker.Advance(0, 60, Ping(Eight, 1500), Road, Options);

        Assert.Equal(ProgressKind.OffRoute, tooSoon.Kind);
        Assert.Equal(0, tooSoon.DistanceAlongMeters);
        Assert.Equal(ProgressKind.Advanced, later.Kind);
        Assert.Equal(1500, later.DistanceAlongMeters, 1);
    }

    [Fact]
    public void Twenty_metres_backward_is_jitter_and_keeps_the_distance()
    {
        var step = ProgressTracker.Advance(1000, 30, Ping(Eight, 980), Road, Options);

        Assert.Equal(ProgressKind.Held, step.Kind);
        Assert.Equal(1000, step.DistanceAlongMeters);
        Assert.Equal(980, step.RawAlongMeters, 1);
    }

    [Fact]
    public void Two_hundred_metres_backward_is_ignored_and_reported_as_a_backward_jump()
    {
        var step = ProgressTracker.Advance(1000, 30, Ping(Eight, 800), Road, Options);

        Assert.Equal(ProgressKind.BackwardIgnored, step.Kind);
        Assert.Equal(1000, step.DistanceAlongMeters);
        Assert.Equal(800, step.RawAlongMeters, 1);
    }

    [Fact]
    public void A_ping_far_from_the_route_is_off_route_and_the_distance_stays()
    {
        var step = ProgressTracker.Advance(1000, 30, Ping(Eight, 1100, north: 300), Road, Options);

        Assert.Equal(ProgressKind.OffRoute, step.Kind);
        Assert.Equal(1000, step.DistanceAlongMeters);
        Assert.True(step.OffsetMeters > Options.OffRouteMeters);
    }

    [Fact]
    public void A_bearing_against_the_direction_of_travel_does_not_project_onto_the_route()
    {
        var facing = ProgressTracker.Advance(1000, 30, Ping(Eight, 1100, bearing: 270), Road, Options);
        var stopped = ProgressTracker.Advance(1000, 30, Ping(Eight, 1100, bearing: null), Road, Options);

        Assert.Equal(ProgressKind.OffRoute, facing.Kind);
        Assert.Equal(ProgressKind.Advanced, stopped.Kind); // no bearing means stopped: the check is skipped
    }

    [Theory]
    [InlineData(225)]
    [InlineData(270)]
    public void A_bus_standing_where_it_was_with_a_stale_bearing_is_held_not_off_route(double bearing)
    {
        var step = ProgressTracker.Advance(1000, 30, Ping(Eight, 1005, north: 5, bearing: bearing), Road, Options);

        Assert.Equal(ProgressKind.Held, step.Kind);
        Assert.Equal(1000, step.DistanceAlongMeters);
    }

    [Fact]
    public void A_seed_with_a_floor_lands_no_earlier_than_it()
    {
        // The corner where the loop starts and ends, early in the trip: without a floor this is the start of the loop.
        var loop = MakePattern("loop", Loop, 0, 2, 4);
        var trip = MakeTrip("loop-trip", loop, 8 * 3600);

        var step = ProgressTracker.Seed(trip, loop, Ping(Eight.AddSeconds(5), 0), Utc, Options, minAlongMeters: 2000);

        Assert.Equal(4000, step.DistanceAlongMeters, 1);
    }

    [Fact]
    public void The_distance_stops_at_the_end_of_the_pattern()
    {
        var step = ProgressTracker.Advance(2990, 30, Ping(Eight, 3040), Road, Options);

        Assert.Equal(ProgressKind.Advanced, step.Kind);
        Assert.Equal(3000, step.DistanceAlongMeters, 1);
    }

    [Fact]
    public void Stops_crossed_are_those_in_the_half_open_interval_after_the_old_distance()
    {
        Assert.Equal(1..2, ProgressTracker.StopsCrossed(Road, 500, 1010));
        Assert.Equal(2..3, ProgressTracker.StopsCrossed(Road, 1010, 2100)); // S1 is not crossed twice
        Assert.Equal(1..3, ProgressTracker.StopsCrossed(Road, 100, 2500));
        Assert.Equal(1..1, ProgressTracker.StopsCrossed(Road, 0, 100)); // the first stop is never crossed
        Assert.Equal(0..0, ProgressTracker.StopsCrossed(Road, 500, 500));
    }
}
