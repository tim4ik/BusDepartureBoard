using BusDepartureBoard.Domain;
using Microsoft.Extensions.Time.Testing;

namespace BusDepartureBoard.Engine.Tests;

public class EngineTests
{
    [Fact]
    public void Empty_batch_publishes_a_snapshot_stamped_with_the_injected_time()
    {
        var clock = new FakeTimeProvider(new DateTimeOffset(2026, 11, 25, 8, 0, 0, TimeSpan.Zero));
        var engine = new Engine(
            Network.Empty(new DateOnly(2026, 11, 25)), new LineOriginTimeMatcher(), new ScheduleDelayPredictor());

        var result = engine.Apply(new PingBatch(clock.GetUtcNow().AddSeconds(-3), []), clock.GetUtcNow());

        Assert.Equal(clock.GetUtcNow(), result.Snapshot.GeneratedAt);
        Assert.Equal(TimeSpan.FromSeconds(3), result.Snapshot.FeedLag);
        Assert.Empty(result.Passages);
    }
}
