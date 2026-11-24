using System.Threading.Channels;
using BusDepartureBoard.Domain;
using BusDepartureBoard.Engine;

namespace BusDepartureBoard.ApiService.Services;

/// <summary>
/// The engine's single consumer: reads batches from the channel, calls <c>Engine.Apply(batch, now)</c>, publishes the
/// snapshot by reference swap and forwards passages to the writer channel. All mutable state lives behind this loop.
/// </summary>
public sealed class EngineService(
    INetworkProvider networkProvider,
    ITripMatcher matcher,
    IEtaPredictor predictor,
    Channel<PingBatch> batches,
    Channel<StopPassage> passages,
    SnapshotHolder snapshots,
    NetworkHolder networks,
    TimeProvider time,
    TimeZoneInfo zone,
    ILogger<EngineService> log) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var serviceDate = ServiceTime.LocalDate(time.GetUtcNow(), zone);
        var network = await LoadNetworkAsync(serviceDate, stoppingToken);
        networks.Publish(network);
        log.LogInformation("Network {Version} loaded for {ServiceDate}: {Stops} stops, {Trips} trips",
            network.Version, network.ServiceDate, network.Stops.Count, network.Trips.Count);

        var engine = new Engine.Engine(network, matcher, predictor);

        await foreach (var batch in batches.Reader.ReadAllAsync(stoppingToken))
        {
            var result = engine.Apply(batch, time.GetUtcNow());
            snapshots.Publish(result.Snapshot);
            foreach (var passage in result.Passages)
            {
                await passages.Writer.WriteAsync(passage, stoppingToken);
            }
        }
    }

    /// <summary>
    /// A timetable that cannot be loaded must not stop the host: the poller would stop with it, and the raw archive is
    /// the one thing that cannot be rebuilt later. So any failure other than shutdown runs on an empty network.
    /// </summary>
    private async Task<Network> LoadNetworkAsync(DateOnly serviceDate, CancellationToken ct)
    {
        try
        {
            return await networkProvider.LoadAsync(serviceDate, ct);
        }
        catch (Exception ex) when (!ct.IsCancellationRequested && ex is not OutOfMemoryException)
        {
            log.LogError(ex, "Loading the network failed; running with an empty network.");
            return Network.Empty(serviceDate, "unloaded");
        }
    }
}
