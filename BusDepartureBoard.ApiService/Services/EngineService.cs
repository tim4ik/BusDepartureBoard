using System.Threading.Channels;
using BusDepartureBoard.Domain;
using Microsoft.Extensions.Options;
using BusDepartureBoard.Engine;
using BusDepartureBoard.Engine.Prediction;
using BusDepartureBoard.Engine.Publishing;
using BusDepartureBoard.Engine.Tracking;

namespace BusDepartureBoard.ApiService.Services;

/// <summary>
/// The engine's single consumer: reads batches from the channel, calls <c>Engine.Apply(batch, now)</c>, publishes the
/// snapshot by reference swap and forwards passages to the writer channel. All mutable state lives behind this loop. It
/// never waits on the passage channel: when the writer has fallen <see cref="PipelineOptions.PassageCapacity"/> behind,
/// passages are dropped and counted, so a stalled database cannot freeze the boards.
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
    ILogger<EngineService> log,
    TrackingOptions? tracking = null,
    PredictionOptions? prediction = null,
    IOptions<PipelineOptions>? pipeline = null) : BackgroundService
{
    private readonly PipelineOptions _pipeline = pipeline?.Value ?? new PipelineOptions();

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var serviceDate = ServiceTime.LocalDate(time.GetUtcNow(), zone);
        var network = await LoadNetworkAsync(serviceDate, stoppingToken);
        networks.Publish(network);
        log.LogInformation("Network {Version} loaded for {ServiceDate}: {Stops} stops, {Trips} trips",
            network.Version, network.ServiceDate, network.Stops.Count, network.Trips.Count);

        var engine = new Engine.Engine(network, matcher, predictor, zone, tracking, prediction);
        var minute = new MatchStats();
        var droppedPassages = 0;
        var nextLog = time.GetUtcNow() + _pipeline.StatsInterval;

        // A network holds one service day (and the edges of the days either side), so a new local date needs a new one.
        // It loads beside the loop, which keeps ticking on the old network until the new one is ready. A network that came
        // up empty (the load failed) is retried the same way.
        Task<Network>? reload = null;
        var reloadDate = serviceDate;
        var retryAt = network.Trips.Count == 0 ? time.GetUtcNow() + _pipeline.NetworkReloadRetry : DateTimeOffset.MinValue;

        await foreach (var batch in batches.Reader.ReadAllAsync(stoppingToken))
        {
            var now = time.GetUtcNow();
            var today = ServiceTime.LocalDate(now, zone);
            if (reload is null && (today != serviceDate || network.Trips.Count == 0) && now >= retryAt)
            {
                reloadDate = today;
                reload = LoadNetworkAsync(today, stoppingToken);
            }

            if (reload is { IsCompleted: true })
            {
                var next = await reload;
                reload = null;
                if (next.Trips.Count == 0)
                {
                    // Yesterday's network still has today's early trips; an empty one has nothing. Try again later.
                    log.LogWarning("Reloading the network for {ServiceDate} gave no trips; keeping {Version} and retrying in {Retry}.",
                        reloadDate, network.Version, _pipeline.NetworkReloadRetry);
                    retryAt = now + _pipeline.NetworkReloadRetry;
                }
                else
                {
                    network = next;
                    serviceDate = reloadDate;
                    engine.SetNetwork(network);
                    networks.Publish(network);
                    log.LogInformation("Network {Version} loaded for {ServiceDate}: {Stops} stops, {Trips} trips",
                        network.Version, network.ServiceDate, network.Stops.Count, network.Trips.Count);
                }
            }

            var result = engine.Apply(batch, now);
            snapshots.Publish(result.Snapshot);
            foreach (var passage in result.Passages)
            {
                if (!passages.Writer.TryWrite(passage))
                {
                    droppedPassages++;
                }
            }

            minute.Add(result.Stats);
            if (now >= nextLog)
            {
                LogMatchStats(minute);
                if (droppedPassages > 0)
                {
                    log.LogWarning("Dropped {Count} stop passages: the passage writer is {Capacity} behind.",
                        droppedPassages, _pipeline.PassageCapacity);
                    droppedPassages = 0;
                }

                minute.Clear();
                nextLog = now + _pipeline.StatsInterval;
            }
        }
    }

    /// <summary>
    /// One structured line per operator. The match rate is matched over fresh vehicles that carry a key; with none it is
    /// null, not 0, so it never reads as every match failing.
    /// </summary>
    private void LogMatchStats(MatchStats stats)
    {
        foreach (var (op, s) in stats.ByOperator.OrderBy(kv => kv.Key, StringComparer.Ordinal))
        {
            log.LogInformation(
                "Match {Operator}: rate {MatchRate:P1} ({Matched}/{Keyed} keyed, {Fresh} fresh, {Vehicles} tracked); " +
                "pings fresh {FreshPings}, repeats {Repeats}, stale-on-arrival {StaleOnArrival}, future {Future}; " +
                "attempts matched {OutcomeMatched}, by-line-time {OutcomeLineTime}, no-key {OutcomeNoKey}, no-trip {OutcomeNoTrip}, " +
                "ambiguous {OutcomeAmbiguous}, off-pattern {OutcomeOffPattern}, trip-taken {OutcomeTripTaken}; " +
                "off-route {OffRoute}, unmatches {Unmatches}, backward {Backward}, passages {Passages}; " +
                "live trips {LiveTrips}, implausible delays {Implausible}, board live {BoardLive}, inferred {BoardInferred}, " +
                "schedule {BoardSchedule}; inference started {Inferred}, confirmed {Confirmed}, route-change {RouteChange}, " +
                "depot {Depot}, taken {Taken}, expired {Expired}, lost {InferenceLost}",
                op, s.MatchRate, s.MatchedVehicles, s.KeyedVehicles, s.FreshVehicles, s.Vehicles,
                s.FreshPings, s.RepeatsDropped, s.StaleOnArrivalDropped, s.FutureDropped,
                s.Outcome(MatchOutcome.Matched), s.Outcome(MatchOutcome.MatchedByLineTime), s.Outcome(MatchOutcome.NoKey),
                s.Outcome(MatchOutcome.NoTrip), s.Outcome(MatchOutcome.Ambiguous), s.Outcome(MatchOutcome.OffPattern),
                s.Outcome(MatchOutcome.TripTaken),
                s.OffRoutePings, s.Unmatches, s.BackwardJumps, s.Passages,
                s.LiveTrips, s.ImplausibleDelays, s.BoardLive, s.BoardInferred, s.BoardSchedule,
                s.InferredTrips, s.InferenceConfirmed, s.InferenceRouteChange, s.InferenceDepot, s.InferenceTaken,
                s.InferenceExpired, s.InferenceLost);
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
