using BusDepartureBoard.Domain;

namespace BusDepartureBoard.Engine.Tests;

public class ServiceTimeTests
{
    private static readonly TimeZoneInfo London = TimeZoneInfo.FindSystemTimeZoneById("Europe/London");

    [Fact]
    public void Winter_time_is_utc()
    {
        var t = new ServiceTime(new DateOnly(2026, 11, 25), 8 * 3600 + 14 * 60);
        Assert.Equal(new DateTimeOffset(2026, 11, 25, 8, 14, 0, TimeSpan.Zero), t.ToUtc(London));
    }

    [Fact]
    public void Summer_time_is_one_hour_ahead_of_utc()
    {
        var t = new ServiceTime(new DateOnly(2026, 7, 1), 8 * 3600);
        Assert.Equal(new DateTimeOffset(2026, 7, 1, 7, 0, 0, TimeSpan.Zero), t.ToUtc(London));
    }

    [Fact]
    public void Times_past_midnight_roll_into_the_next_day()
    {
        var t = new ServiceTime(new DateOnly(2026, 11, 25), 25 * 3600);
        Assert.Equal(new DateTimeOffset(2026, 11, 26, 1, 0, 0, TimeSpan.Zero), t.ToUtc(London));
    }

    [Fact]
    public void Seconds_are_elapsed_time_from_noon_minus_twelve_hours_across_the_spring_change()
    {
        // 29 Mar 2026: clocks go forward at 01:00 UTC. Noon BST is 11:00 UTC, so seconds 0 is 23:00 UTC on the 28th,
        // and 24 elapsed hours later is 23:00 UTC on the 29th (00:00 BST on the 30th, an hour past local midnight).
        var date = new DateOnly(2026, 3, 29);
        Assert.Equal(new DateTimeOffset(2026, 3, 28, 23, 0, 0, TimeSpan.Zero), new ServiceTime(date, 0).ToUtc(London));
        Assert.Equal(new DateTimeOffset(2026, 3, 29, 23, 0, 0, TimeSpan.Zero), new ServiceTime(date, 24 * 3600).ToUtc(London));
    }

    [Fact]
    public void A_clock_day_runs_from_this_dates_start_to_the_next()
    {
        var (from, to) = ServiceTime.ClockDay(new DateOnly(2026, 11, 25), London);
        Assert.Equal(new DateTimeOffset(2026, 11, 25, 0, 0, 0, TimeSpan.Zero), from);
        Assert.Equal(new DateTimeOffset(2026, 11, 26, 0, 0, 0, TimeSpan.Zero), to);
        Assert.Equal(from, ServiceTime.StartOfDay(new DateOnly(2026, 11, 25), London));
    }

    [Fact]
    public void The_local_date_follows_the_zone_not_utc()
    {
        // 23:30 UTC on 1 July is 00:30 BST on 2 July.
        var at = new DateTimeOffset(2026, 7, 1, 23, 30, 0, TimeSpan.Zero);
        Assert.Equal(new DateOnly(2026, 7, 2), ServiceTime.LocalDate(at, London));
        Assert.Equal(new DateOnly(2026, 11, 25),
            ServiceTime.LocalDate(new DateTimeOffset(2026, 11, 25, 23, 30, 0, TimeSpan.Zero), London));
    }

    [Theory]
    [InlineData(53.95, -1.05, true)]
    [InlineData(53.90, -1.20, true)]   // the edges are inside
    [InlineData(54.03, -1.05, false)]
    [InlineData(53.95, -0.90, false)]
    public void The_bounding_box_contains_its_edges(double lat, double lon, bool inside)
    {
        var box = new BoundingBox { MinLat = 53.90, MaxLat = 54.02, MinLon = -1.20, MaxLon = -0.98 };
        Assert.Equal(inside, box.Contains(lat, lon));
    }

    [Theory]
    [InlineData("*", null)]
    [InlineData("", null)]
    [InlineData("  ", null)]
    [InlineData("FYOR", new[] { "FYOR" })]
    [InlineData(" FYOR, EYMS ,FYOR,", new[] { "FYOR", "EYMS" })]
    public void The_operator_filter_is_null_for_all_operators_and_otherwise_the_listed_nocs(string text, string[]? expected)
    {
        var filter = new ScopeOptions { Operators = text }.OperatorFilter();
        if (expected is null)
        {
            Assert.Null(filter);
        }
        else
        {
            Assert.Equal(expected, filter);
        }
    }
}

public class TravelDirectionTests
{
    [Theory]
    [InlineData("0", TravelDirection.Outbound)]
    [InlineData("1", TravelDirection.Inbound)]
    [InlineData(" 1 ", TravelDirection.Inbound)]
    [InlineData("2", null)]
    [InlineData("", null)]
    [InlineData(null, null)]
    public void Gtfs_direction_id_maps_to_a_direction_or_none(string? text, TravelDirection? expected) =>
        Assert.Equal(expected, TravelDirections.FromGtfs(text));

    [Theory]
    [InlineData("outbound", TravelDirection.Outbound)]
    [InlineData("Inbound", TravelDirection.Inbound)]
    [InlineData("INBOUND ", TravelDirection.Inbound)]
    [InlineData("clockwise", null)]
    [InlineData("1", null)]
    [InlineData(null, null)]
    public void Siri_direction_ref_maps_to_a_direction_or_none(string? text, TravelDirection? expected) =>
        Assert.Equal(expected, TravelDirections.FromSiri(text));

    [Fact]
    public void The_two_feeds_agree_on_the_pairing_the_block_6_audit_found()
    {
        Assert.Equal(TravelDirections.FromGtfs("1"), TravelDirections.FromSiri("inbound"));
        Assert.Equal(TravelDirections.FromGtfs("0"), TravelDirections.FromSiri("outbound"));
    }
}
