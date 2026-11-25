using System.Threading.Channels;
using BusDepartureBoard.ApiService.Services;
using BusDepartureBoard.Domain;
using BusDepartureBoard.Engine.Prediction;
using BusDepartureBoard.Engine.Publishing;
using BusDepartureBoard.Engine.Tracking;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;

namespace BusDepartureBoard.ApiService.Tests;

public class EngineServiceTests
{
    private sealed class FakeNetworkProvider(Func<DateOnly, CancellationToken, Task<Network>> load) : INetworkProvider
    {
        public DateOnly? RequestedDate { get; private set; }

        public List<DateOnly> Requested { get; } = [];

        public Task<Network> LoadAsync(DateOnly serviceDate, CancellationToken ct)
        {
            RequestedDate = serviceDate;
            lock (Requested)
            {
                Requested.Add(serviceDate);
            }

            return load(serviceDate, ct);
        }
    }

    private sealed record Harness(
        EngineService Service, NetworkHolder Networks, SnapshotHolder Snapshots, Channel<PingBatch> Batches, FakeTimeProvider Time);

    private static Harness CreateHarness(INetworkProvider provider, DateTimeOffset now)
    {
        var networks = new NetworkHolder();
        var snapshots = new SnapshotHolder();
        var batches = Channel.CreateUnbounded<PingBatch>();
        var time = new FakeTimeProvider(now);
        var service = new EngineService(
            provider,
            new LineOriginTimeMatcher(),
            new ScheduleDelayPredictor(TimeZoneInfo.FindSystemTimeZoneById("Europe/London")),
            batches,
            Channel.CreateUnbounded<StopPassage>(),
            snapshots,
            networks,
            time,
            TimeZoneInfo.FindSystemTimeZoneById("Europe/London"),
            NullLogger<EngineService>.Instance);
        return new Harness(service, networks, snapshots, batches, time);
    }

    private static (EngineService Service, NetworkHolder Networks) Create(INetworkProvider provider, DateTimeOffset now)
    {
        var h = CreateHarness(provider, now);
        return (h.Service, h.Networks);
    }

    /// <summary>A network for the date with one (empty) trip: enough for the service to count it as loaded.</summary>
    private static Network WithATrip(DateOnly date) => new()
    {
        Version = "v" + date.ToString("yyyyMMdd"),
        ServiceDate = date,
        Trips = new Dictionary<TripRef, Trip>
        {
            [new TripRef("t", date)] = new Trip("t", "OP", "1", null, "End", null, null, "p", date, []),
        },
    };

    /// <summary>Sends an empty batch at the fake clock's time and waits until the engine has ticked on it.</summary>
    private static async Task TickAsync(Harness h)
    {
        var before = h.Snapshots.Current.Generation;
        await h.Batches.Writer.WriteAsync(new PingBatch(h.Time.GetUtcNow(), []));
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        while (h.Snapshots.Current.Generation == before)
        {
            await Task.Delay(10, timeout.Token);
        }
    }

    private static async Task<Network> WaitForNetwork(NetworkHolder networks)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        while (networks.Current is null)
        {
            await Task.Delay(10, timeout.Token);
        }

        return networks.Current;
    }

    [Fact]
    public async Task The_network_is_loaded_for_the_local_service_date_and_published()
    {
        var loaded = Network.Empty(new DateOnly(2026, 7, 2), "real");
        var provider = new FakeNetworkProvider((_, _) => Task.FromResult(loaded));
        // 23:30 UTC on 1 July is 00:30 BST on the 2nd.
        var (service, networks) = Create(provider, new DateTimeOffset(2026, 7, 1, 23, 30, 0, TimeSpan.Zero));

        await service.StartAsync(CancellationToken.None);
        var network = await WaitForNetwork(networks);
        await service.StopAsync(CancellationToken.None);

        Assert.Same(loaded, network);
        Assert.Equal(new DateOnly(2026, 7, 2), provider.RequestedDate);
    }

    [Fact]
    public async Task A_network_that_cannot_be_loaded_leaves_the_service_running_on_an_empty_network()
    {
        var provider = new FakeNetworkProvider((_, _) => throw new InvalidOperationException("a parser bug"));
        var (service, networks) = Create(provider, new DateTimeOffset(2026, 11, 23, 8, 0, 0, TimeSpan.Zero));

        await service.StartAsync(CancellationToken.None);
        var network = await WaitForNetwork(networks);

        Assert.Equal("unloaded", network.Version);
        Assert.Equal(new DateOnly(2026, 11, 23), network.ServiceDate);
        Assert.Empty(network.Trips);
        Assert.False(service.ExecuteTask!.IsFaulted); // the host would have stopped if it had faulted
        await service.StopAsync(CancellationToken.None);
    }

    [Fact]
    public async Task A_new_local_date_loads_that_days_network_and_swaps_it_in()
    {
        var provider = new FakeNetworkProvider((date, _) => Task.FromResult(WithATrip(date)));
        var h = CreateHarness(provider, new DateTimeOffset(2026, 11, 23, 23, 58, 0, TimeSpan.Zero)); // GMT: local = UTC
        await h.Service.StartAsync(CancellationToken.None);
        Assert.Equal(new DateOnly(2026, 11, 23), (await WaitForNetwork(h.Networks)).ServiceDate);

        await TickAsync(h); // still the 23rd: nothing to load
        h.Time.Advance(TimeSpan.FromMinutes(3));
        await TickAsync(h); // 00:01 on the 24th
        await h.Service.StopAsync(CancellationToken.None);

        Assert.Equal([new DateOnly(2026, 11, 23), new DateOnly(2026, 11, 24)], provider.Requested);
        Assert.Equal(new DateOnly(2026, 11, 24), h.Networks.Current!.ServiceDate);
    }

    [Fact]
    public async Task A_new_days_network_that_comes_back_empty_keeps_the_old_one_and_is_retried_later()
    {
        var first = WithATrip(new DateOnly(2026, 11, 23));
        var provider = new FakeNetworkProvider((date, _) =>
            Task.FromResult(date.Day == 23 ? first : Network.Empty(date, "unloaded")));
        var h = CreateHarness(provider, new DateTimeOffset(2026, 11, 23, 23, 58, 0, TimeSpan.Zero));
        await h.Service.StartAsync(CancellationToken.None);
        await WaitForNetwork(h.Networks);

        h.Time.Advance(TimeSpan.FromMinutes(3));
        await TickAsync(h); // loads the 24th: empty
        h.Time.Advance(TimeSpan.FromMinutes(1));
        await TickAsync(h); // too soon to retry
        var beforeRetry = provider.Requested.Count;
        h.Time.Advance(new PipelineOptions().NetworkReloadRetry);
        await TickAsync(h); // retried
        await h.Service.StopAsync(CancellationToken.None);

        Assert.Same(first, h.Networks.Current);
        Assert.Equal(2, beforeRetry);
        Assert.Equal(3, provider.Requested.Count);
    }

    [Fact]
    public async Task Shutting_down_during_the_load_is_not_swallowed()
    {
        var provider = new FakeNetworkProvider(async (_, ct) =>
        {
            await Task.Delay(Timeout.Infinite, ct);
            return Network.Empty(new DateOnly(2026, 11, 23));
        });
        var (service, networks) = Create(provider, new DateTimeOffset(2026, 11, 23, 8, 0, 0, TimeSpan.Zero));

        await service.StartAsync(CancellationToken.None);
        await service.StopAsync(CancellationToken.None);

        Assert.Null(networks.Current);
    }
}
