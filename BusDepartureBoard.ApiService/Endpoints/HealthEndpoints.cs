using BusDepartureBoard.Domain;
using BusDepartureBoard.Engine;

namespace BusDepartureBoard.ApiService.Endpoints;

internal static class HealthEndpoints
{
    public static void Map(IEndpointRouteBuilder app) =>
        app.MapGet("/healthz", GetHealth).WithName("Healthz");

    private static IResult GetHealth(SnapshotHolder snapshots, NetworkHolder networks, FeedStatus feed)
    {
        var snapshot = snapshots.Current;
        var network = networks.Current;
        var feedStatus = feed.Current;
        var vehicles = snapshot.Vehicles.Count;
        var matched = snapshot.Vehicles.Count(v => v.State == TrackState.Matched);

        return Results.Ok(new HealthDto(
            Generation: snapshot.Generation,
            LastTick: snapshot.Generation == 0 ? null : snapshot.GeneratedAt,
            FeedLagSeconds: snapshot.FeedLag?.TotalSeconds,
            Vehicles: vehicles,
            MatchedRatio: vehicles == 0 ? null : (double)matched / vehicles,
            ByOperator: snapshot.Vehicles
                .GroupBy(v => v.Vehicle.Operator)
                .OrderBy(g => g.Key, StringComparer.Ordinal)
                .ToDictionary(g => g.Key, g => new OperatorHealthDto(g.Count(), g.Count(v => v.State == TrackState.Matched))),
            Feed: new FeedHealthDto(
                feedStatus.LastFetchAt,
                feedStatus.LastSuccessAt,
                feedStatus.LastHttpStatus,
                feedStatus.LastError,
                feedStatus.ConsecutiveFailures),
            NetworkVersion: network?.Version,
            NetworkServiceDate: network?.ServiceDate,
            GtfsFileDate: network?.SourceFileDate));
    }
}
