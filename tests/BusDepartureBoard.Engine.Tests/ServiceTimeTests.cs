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
}
