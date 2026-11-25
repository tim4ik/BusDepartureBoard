using BusDepartureBoard.Domain;
using BusDepartureBoard.Engine.Prediction;
using BusDepartureBoard.Engine.Tracking;
using Microsoft.Extensions.Time.Testing;

namespace BusDepartureBoard.Engine.Tests;

public class EngineTests
{
    private static VehiclePing Ping(DateTimeOffset recordedAt) =>
        new(new VehicleId("FYOR", "V1"), recordedAt, 53.95, -1.08, null, null, null, null, null, null, null, null);

    [Fact]
    public void Feed_lag_is_fetch_time_minus_the_newest_recorded_at_in_the_batch()
    {
        var clock = new FakeTimeProvider(new DateTimeOffset(2026, 11, 25, 8, 0, 0, TimeSpan.Zero));
        var engine = new Engine(
            Network.Empty(new DateOnly(2026, 11, 25)), new LineOriginTimeMatcher(), new ScheduleDelayPredictor(TimeZoneInfo.Utc),
            TimeZoneInfo.Utc);
        var fetched = clock.GetUtcNow();

        var result = engine.Apply(
            new PingBatch(fetched, [Ping(fetched.AddSeconds(-40)), Ping(fetched.AddSeconds(-12))]), fetched);

        Assert.Equal(TimeSpan.FromSeconds(12), result.Snapshot.FeedLag);
    }

    [Fact]
    public void Empty_batch_publishes_a_snapshot_stamped_with_the_injected_time()
    {
        var clock = new FakeTimeProvider(new DateTimeOffset(2026, 11, 25, 8, 0, 0, TimeSpan.Zero));
        var engine = new Engine(
            Network.Empty(new DateOnly(2026, 11, 25)), new LineOriginTimeMatcher(), new ScheduleDelayPredictor(TimeZoneInfo.Utc),
            TimeZoneInfo.Utc);

        var result = engine.Apply(new PingBatch(clock.GetUtcNow().AddSeconds(-3), []), clock.GetUtcNow());

        Assert.Equal(clock.GetUtcNow(), result.Snapshot.GeneratedAt);
        Assert.Null(result.Snapshot.FeedLag); // nothing in the batch to measure lag against
        Assert.Empty(result.Passages);
    }
}
