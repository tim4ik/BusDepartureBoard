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
    ILogger<EngineService> log,
    TrackingOptions? tracking = null,
    PredictionOptions? prediction = null) : BackgroundService
{
    private static readonly TimeSpan StatsInterval = TimeSpan.FromMinutes(1);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var serviceDate = ServiceTime.LocalDate(time.GetUtcNow(), zone);
        var network = await LoadNetworkAsync(serviceDate, stoppingToken);
        networks.Publish(network);
        log.LogInformation("Network {Version} loaded for {ServiceDate}: {Stops} stops, {Trips} trips",
            network.Version, network.ServiceDate, network.Stops.Count, network.Trips.Count);

        var engine = new Engine.Engine(network, matcher, predictor, tracking, zone, prediction);
        var minute = new MatchStats();
        var nextLog = time.GetUtcNow() + StatsInterval;

        await foreach (var batch in batches.Reader.ReadAllAsync(stoppingToken))
        {
            var now = time.GetUtcNow();
            var result = engine.Apply(batch, now);
            snapshots.Publish(result.Snapshot);
            foreach (var passage in result.Passages)
            {
                await passages.Writer.WriteAsync(passage, stoppingToken);
            }

            minute.Add(result.Stats);
            if (now >= nextLog)
            {
                LogMatchStats(minute);
                minute.Clear();
                nextLog = now + StatsInterval;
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
