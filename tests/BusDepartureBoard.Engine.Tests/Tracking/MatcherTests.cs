using BusDepartureBoard.Domain;
using BusDepartureBoard.Engine.Tracking;
using static BusDepartureBoard.Engine.Tests.TestNetwork;

namespace BusDepartureBoard.Engine.Tests.Tracking;

public class MatcherTests
{
    private readonly LineOriginTimeMatcher _matcher = new();

    private static (Network Net, Trip Trip) OneTrip()
    {
        var net = StraightWithOneTrip(out var trip);
        return (net, trip);
    }

    [Fact]
    public void An_exact_hit_matches_the_trip()
    {
        var (net, trip) = OneTrip();

        var result = _matcher.Match(Ping(Eight, 0), net, null);

        Assert.Equal(new MatchResult(Ref(trip.TripId), MatchOutcome.Matched), result);
    }

    [Theory]
    [InlineData(1, true)]
    [InlineData(30, true)]
    [InlineData(-45, true)]
    [InlineData(60, true)]
    [InlineData(-60, true)]
    [InlineData(61, false)]
    [InlineData(-61, false)]
    public void The_aimed_departure_may_be_a_minute_either_side_but_no_more(int offsetSeconds, bool matches)
    {
        var (net, _) = OneTrip();

        var result = _matcher.Match(Ping(Eight, 0, aimed: Eight.AddSeconds(offsetSeconds)), net, null);

        Assert.Equal(matches ? MatchOutcome.Matched : MatchOutcome.NoTrip, result.Outcome);
    }

    [Fact]
    public void An_aimed_departure_with_seconds_matches_the_nearest_departure_within_the_tolerance()
    {
        var pattern = MakePattern("p1", Straight, 0, 1, 2, 3);
        var net = Build([pattern], [MakeTrip("eight", pattern, 8 * 3600), MakeTrip("eight-one", pattern, 8 * 3600 + 60)]);

        // 40 s after 08:00 and 20 s before 08:01.
        var result = _matcher.Match(Ping(Eight, 0, aimed: Eight.AddSeconds(40)), net, null);

        Assert.Equal(new MatchResult(Ref("eight-one"), MatchOutcome.Matched), result);
    }

    [Fact]
    public void A_prior_track_keeps_its_trip_when_a_ping_leaves_out_the_origin()
    {
        var (net, trip) = OneTrip();
        var prior = new VehicleTrack
        {
            Vehicle = new VehicleId("OP", "V1"),
            Trip = Ref(trip.TripId),
            MatchedKey = MatchKey.From(Ping(Eight, 0)),
        };

        var result = _matcher.Match(Ping(Eight, 500, origin: null), net, prior);

        Assert.Equal(new MatchResult(Ref(trip.TripId), MatchOutcome.Matched), result);
    }

    [Fact]
    public void The_published_line_name_is_tried_when_the_line_ref_finds_nothing()
    {
        var (net, trip) = OneTrip();

        var result = _matcher.Match(Ping(Eight, 0, line: "X1", published: "1"), net, null);

        Assert.Equal(new MatchResult(Ref(trip.TripId), MatchOutcome.Matched), result);
    }

    [Fact]
    public void An_origin_missing_from_the_timetable_falls_back_to_line_and_time()
    {
        var (net, trip) = OneTrip();

        var result = _matcher.Match(Ping(Eight, 0, origin: "9999 not in gtfs"), net, null);

        Assert.Equal(new MatchResult(Ref(trip.TripId), MatchOutcome.MatchedByLineTime), result);
    }

    [Fact]
    public void A_known_origin_that_finds_no_trip_does_not_fall_back()
    {
        var pattern = MakePattern("p1", Straight, 0, 1, 2, 3);
        var net = Build([pattern], [MakeTrip("t1", pattern, 8 * 3600)], withOriginIndex: false);

        var result = _matcher.Match(Ping(Eight, 0), net, null);

        Assert.Equal(MatchOutcome.NoTrip, result.Outcome);
    }

    [Fact]
    public void Direction_breaks_a_tie_and_a_tie_that_remains_is_ambiguous()
    {
        var pattern = MakePattern("p1", Straight, 0, 1, 2, 3);
        var net = Build([pattern],
            [MakeTrip("out", pattern, 8 * 3600, TravelDirection.Outbound), MakeTrip("in", pattern, 8 * 3600, TravelDirection.Inbound)]);

        var inbound = _matcher.Match(Ping(Eight, 0, direction: TravelDirection.Inbound), net, null);
        var clockwise = _matcher.Match(Ping(Eight, 0, direction: null), net, null); // the parser maps "clockwise" to none

        Assert.Equal(new MatchResult(Ref("in"), MatchOutcome.Matched), inbound);
        Assert.Equal(new MatchResult(null, MatchOutcome.Ambiguous), clockwise);
    }

    [Fact]
    public void Of_several_candidates_the_one_whose_pattern_passes_the_ping_wins()
    {
        var here = MakePattern("here", Straight, 0, 1, 2, 3);
        var elsewhere = MakePattern("elsewhere", Straight.Select(p => (p.East, p.North + 5000)).ToArray(), 0, 1, 2, 3);
        var net = Build([here, elsewhere],
            [MakeTrip("a", here, 8 * 3600), MakeTrip("b", elsewhere, 8 * 3600)]);

        var result = _matcher.Match(Ping(Eight, 100), net, null);

        Assert.Equal(new MatchResult(Ref("a"), MatchOutcome.Matched), result);
    }

    [Fact]
    public void A_ping_200_metres_from_the_pattern_is_off_pattern()
    {
        var (net, _) = OneTrip();

        var result = _matcher.Match(Ping(Eight, 500, north: 200), net, null);

        Assert.Equal(new MatchResult(null, MatchOutcome.OffPattern), result);
    }

    [Fact]
    public void A_prior_track_on_the_same_key_keeps_its_trip_without_a_lookup()
    {
        // The index is empty, so only reuse can answer.
        var pattern = MakePattern("p1", Straight, 0, 1, 2, 3);
        var trip = MakeTrip("t1", pattern, 8 * 3600);
        var net = Build([pattern], [trip], withOriginIndex: false);
        var ping = Ping(Eight, 500);
        var prior = new VehicleTrack
        {
            Vehicle = ping.Vehicle,
            Trip = Ref("t1"),
            MatchedKey = MatchKey.From(ping),
        };

        Assert.Equal(new MatchResult(Ref("t1"), MatchOutcome.Matched), _matcher.Match(ping, net, prior));
        Assert.Equal(MatchOutcome.NoTrip, _matcher.Match(ping, net, null).Outcome);
    }

    [Fact]
    public void A_ping_without_a_line_or_an_aimed_departure_has_no_key()
    {
        var (net, _) = OneTrip();

        Assert.Equal(MatchOutcome.NoKey, _matcher.Match(Ping(Eight, 0, keyed: false), net, null).Outcome);
        Assert.Equal(MatchOutcome.NoKey, _matcher.Match(Ping(Eight, 0, line: null), net, null).Outcome);
    }
}
