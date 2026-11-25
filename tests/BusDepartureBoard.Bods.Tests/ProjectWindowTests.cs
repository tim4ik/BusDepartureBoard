using BusDepartureBoard.Domain;

namespace BusDepartureBoard.Bods.Tests;

public class ProjectWindowTests
{
    private const double MetersPerDegree = 6_371_008.8 * Math.PI / 180.0;

    /// <summary>A point (east, north) metres from 54°N, 1°W.</summary>
    private static (double Lat, double Lon) At(double east, double north = 0) =>
        (54.0 + north / MetersPerDegree, -1.0 + east / (MetersPerDegree * Math.Cos(54.0 * Math.PI / 180.0)));

    private static (double Lat, double Lon)[] Line(params (double East, double North)[] points) =>
        points.Select(p => At(p.East, p.North)).ToArray();

    private static PolylineProjection? Window(
        (double Lat, double Lon)[] line, (double Lat, double Lon) at, double min, double max, double? bearing = null) =>
        Polylines.ProjectWindow(
            line, Polylines.CumulativeMeters(line), at.Lat, at.Lon, min, max, BearingFilter.From(bearing, 90));

    [Fact]
    public void The_window_bounds_what_can_be_projected_onto()
    {
        var straight = Line((0, 0), (1000, 0), (2000, 0), (3000, 0));
        var ping = At(1500, 30);

        var inside = Window(straight, ping, 1000, 2000)!.Value;
        var before = Window(straight, ping, 0, 1000)!.Value;
        var after = Window(straight, ping, 2000, 3000)!.Value;

        Assert.Equal(1500, inside.AlongMeters, 1);
        Assert.Equal(30, inside.OffsetMeters, 1);
        Assert.Equal(1000, before.AlongMeters, 1); // clamped to the top of the window
        Assert.Equal(2000, after.AlongMeters, 1); // clamped to the bottom
        Assert.True(before.OffsetMeters > 500 && after.OffsetMeters > 500, "the offset is the distance to the window, not to the line");
    }

    [Fact]
    public void A_window_past_the_end_or_an_empty_window_has_nothing_to_project_onto()
    {
        var straight = Line((0, 0), (1000, 0));

        Assert.Null(Window(straight, At(500), 2000, 3000));
        Assert.Null(Window(straight, At(500), 800, 200));
        Assert.Null(Polylines.ProjectWindow(Line((0, 0)), [0], 54, -1, 0, 100));
    }

    [Fact]
    public void A_segment_facing_the_wrong_way_is_rejected_and_a_missing_bearing_skips_the_check()
    {
        // Out east along the road and back west along a parallel one 20 m north; the ping is nearer the outbound lane.
        var outAndBack = Line((0, 0), (1000, 0), (1000, 20), (0, 20));
        var ping = At(500, 5);

        var east = Window(outAndBack, ping, 0, 2020, bearing: 90)!.Value;
        var west = Window(outAndBack, ping, 0, 2020, bearing: 270)!.Value;
        var stopped = Window(outAndBack, ping, 0, 2020)!.Value;

        Assert.Equal(500, east.AlongMeters, 1);
        Assert.Equal(1520, west.AlongMeters, 1);
        Assert.Equal(500, stopped.AlongMeters, 1);
    }

    [Fact]
    public void A_bearing_up_to_90_degrees_off_still_counts_as_the_same_way()
    {
        var east = Line((0, 0), (1000, 0));

        Assert.NotNull(Window(east, At(500), 0, 1000, bearing: 0)); // due north: 90° off
        Assert.NotNull(Window(east, At(500), 0, 1000, bearing: 1)); // 89° off
        Assert.Null(Window(east, At(500), 0, 1000, bearing: 200)); // 110° off
    }

    [Fact]
    public void A_loop_resolves_to_the_window_not_the_earliest_pass()
    {
        // A square that comes back to its start and goes round again: (500, 0) is passed at 500 m and again at 4500 m.
        var twice = Line((0, 0), (1000, 0), (1000, 1000), (0, 1000), (0, 0), (1000, 0));
        var ping = At(500, 0);

        var first = Window(twice, ping, 0, 1000)!.Value;
        var second = Window(twice, ping, 3500, 5000)!.Value;
        var earliest = Window(twice, ping, 0, 5000)!.Value;

        Assert.Equal(500, first.AlongMeters, 1);
        Assert.Equal(4500, second.AlongMeters, 0);
        Assert.Equal(500, earliest.AlongMeters, 1);
    }

    [Fact]
    public void The_point_at_a_distance_is_found_on_the_right_segment_and_clamped_at_the_ends()
    {
        var l = Line((0, 0), (1000, 0), (1000, 1000));
        var cumulative = Polylines.CumulativeMeters(l);

        var corner = Polylines.PointAt(l, cumulative, 1000);
        var up = Polylines.PointAt(l, cumulative, 1500);

        Assert.Equal(l[1].Lat, corner.Lat, 7);
        Assert.Equal(l[1].Lon, corner.Lon, 7);
        Assert.Equal(At(1000, 500).Lat, up.Lat, 7);
        Assert.Equal(l[0], Polylines.PointAt(l, cumulative, -5));
        Assert.Equal(l[2], Polylines.PointAt(l, cumulative, 99_999));
    }
}
