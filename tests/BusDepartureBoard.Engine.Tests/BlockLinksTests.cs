using BusDepartureBoard.Domain;

namespace BusDepartureBoard.Engine.Tests;

/// <summary><see cref="BlockLinks.Build"/>: which trip a bus runs after the one it finishes.</summary>
public class BlockLinksTests
{
    private static readonly DateOnly Day = new(2026, 11, 25);

    // A at the origin, B 100 m east of it, C 500 m away.
    private static readonly Dictionary<string, Stop> Stops = new()
    {
        ["A"] = new("A", "A", 54.0, -1.0),
        ["B"] = new("B", "B", 54.0, -1.0 + 0.0015),
        ["C"] = new("C", "C", 54.0, -1.0 + 0.0075),
    };

    private static Trip MakeTrip(
        string id, string? block, string from, string to, int departs, int arrives, DateOnly? date = null, string op = "OP",
        string line = "1") =>
        new(id, op, line, null, "x", block, null, "p", date ?? Day,
        [
            new TripStopTime(from, departs, departs, true),
            new TripStopTime(to, arrives, arrives, true, CanBoard: false),
        ]);

    private static Dictionary<TripRef, TripRef> Link(params Trip[] trips) =>
        BlockLinks.Build(trips, Stops, TimeZoneInfo.Utc, new BlockLinkOptions());

    private static TripRef Ref(Trip trip) => new(trip.TripId, trip.ServiceDate);

    [Fact]
    public void Trips_in_one_block_are_linked_in_departure_order()
    {
        var first = MakeTrip("t1", "b", "A", "A", 8 * 3600, 8 * 3600 + 1800);
        var second = MakeTrip("t2", "b", "A", "A", 8 * 3600 + 2400, 9 * 3600);
        var third = MakeTrip("t3", "b", "A", "A", 9 * 3600 + 600, 10 * 3600);

        var links = Link(third, first, second); // given out of order

        Assert.Equal(new Dictionary<TripRef, TripRef> { [Ref(first)] = Ref(second), [Ref(second)] = Ref(third) }, links);
    }

    [Fact]
    public void A_start_a_hundred_metres_from_the_last_stop_still_links()
    {
        var first = MakeTrip("t1", "b", "A", "A", 8 * 3600, 8 * 3600 + 1800);
        var second = MakeTrip("t2", "b", "B", "A", 8 * 3600 + 1900, 9 * 3600);

        Assert.Equal(Ref(second), Link(first, second)[Ref(first)]);
    }

    [Fact]
    public void The_terminus_distance_comes_from_the_options()
    {
        var first = MakeTrip("t1", "b", "A", "A", 8 * 3600, 8 * 3600 + 1800);
        var second = MakeTrip("t2", "b", "B", "A", 8 * 3600 + 1900, 9 * 3600); // starts about 100 m away

        var strict = BlockLinks.Build([first, second], Stops, TimeZoneInfo.Utc, new BlockLinkOptions { MaxTerminusMeters = 50 });

        Assert.Empty(strict);
    }

    [Fact]
    public void There_is_no_link_across_a_gap_of_more_than_an_hour()
    {
        var first = MakeTrip("t1", "b", "A", "A", 8 * 3600, 9 * 3600);
        var near = MakeTrip("t2", "b", "A", "A", 10 * 3600, 11 * 3600);
        var far = MakeTrip("t3", "b", "A", "A", 10 * 3600 + 1, 11 * 3600);

        Assert.Equal(Ref(near), Link(first, near)[Ref(first)]); // exactly an hour is still allowed
        Assert.Empty(Link(first, far));
    }

    [Fact]
    public void There_is_no_link_from_a_last_stop_more_than_two_hundred_metres_from_the_next_origin()
    {
        var first = MakeTrip("t1", "b", "A", "A", 8 * 3600, 8 * 3600 + 1800);
        var second = MakeTrip("t2", "b", "C", "A", 8 * 3600 + 1900, 9 * 3600);

        Assert.Empty(Link(first, second));
    }

    [Fact]
    public void Blocks_of_different_operators_and_different_blocks_do_not_mix()
    {
        var one = MakeTrip("t1", "one", "A", "A", 8 * 3600, 8 * 3600 + 1800);
        var another = MakeTrip("t2", "another", "A", "A", 8 * 3600 + 1900, 9 * 3600);
        var elsewhere = MakeTrip("t3", "one", "A", "A", 8 * 3600 + 1900, 9 * 3600, op: "ELSE");

        Assert.Empty(Link(one, another, elsewhere));
    }

    // --- Guessed links for trips with no block_id ----------------------------------------------------------------

    [Fact]
    public void Without_a_block_id_the_next_trip_of_the_same_line_from_the_same_terminus_is_guessed()
    {
        var first = MakeTrip("t1", null, "A", "A", 8 * 3600, 8 * 3600 + 1800);
        var back = MakeTrip("t2", "", "B", "A", 8 * 3600 + 2100, 9 * 3600); // 100 m away, five minutes later

        Assert.Equal(Ref(back), Link(first, back)[Ref(first)]);
    }

    [Fact]
    public void A_guess_never_crosses_lines_or_operators_or_exceeds_the_gap_or_distance()
    {
        var first = MakeTrip("t1", null, "A", "A", 8 * 3600, 8 * 3600 + 1800);
        var otherLine = MakeTrip("t2", null, "A", "A", 8 * 3600 + 1900, 9 * 3600, line: "2");
        var otherOperator = MakeTrip("t3", null, "A", "A", 8 * 3600 + 1900, 9 * 3600, op: "ELSE");
        var tooLate = MakeTrip("t4", null, "A", "A", 8 * 3600 + 1800 + 1801, 10 * 3600); // 30 minutes and a second
        var tooFar = MakeTrip("t5", null, "C", "A", 8 * 3600 + 1900, 9 * 3600);
        var alreadyGone = MakeTrip("t6", null, "A", "A", 8 * 3600 + 1799, 9 * 3600); // leaves before the first arrives

        Assert.DoesNotContain(Ref(first), Link(first, otherLine, otherOperator, tooLate, tooFar, alreadyGone).Keys);
    }

    [Fact]
    public void Each_trip_is_guessed_as_the_next_of_one_predecessor_in_order_of_arrival()
    {
        var early = MakeTrip("t1", null, "A", "A", 7 * 3600, 8 * 3600);
        var late = MakeTrip("t2", null, "A", "A", 7 * 3600 + 300, 8 * 3600 + 300);
        var firstBack = MakeTrip("t3", null, "A", "A", 8 * 3600 + 600, 9 * 3600);
        var secondBack = MakeTrip("t4", null, "A", "A", 8 * 3600 + 900, 9 * 3600 + 300);

        var links = Link(late, secondBack, early, firstBack);

        Assert.Equal(Ref(firstBack), links[Ref(early)]);
        Assert.Equal(Ref(secondBack), links[Ref(late)]);
    }

    [Fact]
    public void A_trip_with_a_block_id_is_not_guessed_at_and_its_block_link_stands()
    {
        var blocked = MakeTrip("t1", "b", "A", "A", 8 * 3600, 8 * 3600 + 1800);
        var plain = MakeTrip("t2", null, "A", "A", 8 * 3600 + 2000, 9 * 3600);
        var blockedNext = MakeTrip("t3", "b", "A", "A", 8 * 3600 + 2400, 9 * 3600);

        var links = Link(blocked, plain, blockedNext);

        Assert.Equal(Ref(blockedNext), links[Ref(blocked)]);
        Assert.DoesNotContain(Ref(blockedNext), links.Where(kv => kv.Key == Ref(plain)).Select(kv => kv.Value));
        Assert.Single(links);
    }

    [Fact]
    public void A_block_running_past_midnight_links_into_the_next_service_days_trips()
    {
        // 24:10 on the 25th is 00:10 on the 26th; the next day's first trip leaves at 00:30.
        var late = MakeTrip("t1", "b", "A", "A", 23 * 3600, 24 * 3600 + 600);
        var next = MakeTrip("t2", "b", "A", "A", 1800, 3600, date: Day.AddDays(1));

        Assert.Equal(Ref(next), Link(late, next)[Ref(late)]);
    }

    [Fact]
    public void The_same_trip_on_two_days_is_linked_per_day_not_across_them()
    {
        var today = MakeTrip("t1", "b", "A", "A", 8 * 3600, 8 * 3600 + 1800);
        var tomorrow = MakeTrip("t1", "b", "A", "A", 8 * 3600, 8 * 3600 + 1800, date: Day.AddDays(1));

        Assert.Empty(Link(today, tomorrow));
    }
}
