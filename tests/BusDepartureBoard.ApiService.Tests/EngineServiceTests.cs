using System.Threading.Channels;
using BusDepartureBoard.ApiService.Services;
using BusDepartureBoard.Domain;
using BusDepartureBoard.Engine;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;

namespace BusDepartureBoard.ApiService.Tests;

public class EngineServiceTests
{
    private sealed class FakeNetworkProvider(Func<DateOnly, CancellationToken, Task<Network>> load) : INetworkProvider
    {
        public DateOnly? RequestedDate { get; private set; }

        public Task<Network> LoadAsync(DateOnly serviceDate, CancellationToken ct)
        {
            RequestedDate = serviceDate;
            return load(serviceDate, ct);
        }
    }

    private static (EngineService Service, NetworkHolder Networks) Create(INetworkProvider provider, DateTimeOffset now)
    {
        var networks = new NetworkHolder();
        var service = new EngineService(
            provider,
            new LineOriginTimeMatcher(),
            new ScheduleDelayPredictor(),
            Channel.CreateUnbounded<PingBatch>(),
            Channel.CreateUnbounded<StopPassage>(),
            new SnapshotHolder(),
            networks,
            new FakeTimeProvider(now),
            TimeZoneInfo.FindSystemTimeZoneById("Europe/London"),
            NullLogger<EngineService>.Instance);
        return (service, networks);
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
