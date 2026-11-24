using BusDepartureBoard.Domain;
using BusDepartureBoard.Engine;
using Microsoft.Net.Http.Headers;

namespace BusDepartureBoard.ApiService.Endpoints;

/// <summary>Stop search and the departure board for one stop.</summary>
internal static class StopEndpoints
{
    private const int DefaultWindowMinutes = 60;
    private const int MaxWindowMinutes = 180;

    public static void Map(RouteGroupBuilder v1)
    {
        v1.MapGet("/stops/{atco}/departures", GetDepartures).WithName("GetDepartures");
        v1.MapGet("/stops", SearchStops).WithName("SearchStops");
    }

    private static IResult GetDepartures(
        string atco, int? window, HttpContext http, SnapshotHolder snapshots, NetworkHolder networks, TimeProvider time)
    {
        var snapshot = snapshots.Current;
        var etag = new EntityTagHeaderValue($"\"{snapshot.Generation}\"");
        if (http.Request.GetTypedHeaders().IfNoneMatch.Any(t => t.Compare(etag, useStrongComparison: true)))
        {
            return Results.StatusCode(StatusCodes.Status304NotModified);
        }

        http.Response.GetTypedHeaders().ETag = etag;
        var until = time.GetUtcNow().AddMinutes(Math.Clamp(window ?? DefaultWindowMinutes, 1, MaxWindowMinutes));
        var network = networks.Current;
        var departures = snapshot.DeparturesByStop.TryGetValue(atco, out var list)
            ? list.Where(d => d.Expected <= until).OrderBy(d => d.Expected).Select(d => ToDto(d, network)).ToArray()
            : [];
        return Results.Ok(departures);
    }

    private static IResult SearchStops(string? q, string? near, NetworkHolder networks)
    {
        // Only stops inside the scope box: the network also holds the out-of-box stops of whole trips.
        var stops = networks.Current?.GetScopeStops() ?? [];

        if (!string.IsNullOrWhiteSpace(q))
        {
            stops = stops.Where(s =>
                s.Name.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                s.AtcoCode.Equals(q, StringComparison.OrdinalIgnoreCase));
        }
        else if (QueryParsing.TryParseLatLon(near, out var lat, out var lon))
        {
            // Squared planar distance is enough for ranking at city scale.
            var cosLat = Math.Cos(lat * Math.PI / 180);
            stops = stops.OrderBy(s => Math.Pow(s.Lat - lat, 2) + Math.Pow((s.Lon - lon) * cosLat, 2));
        }

        return Results.Ok(stops.Select(s => new StopDto(s.AtcoCode, s.Name, s.Lat, s.Lon)));
    }

    private static DepartureDto ToDto(Departure d, Network? network) => new(
        d.TripId,
        new OperatorDto(d.Operator, network?.OperatorName(d.Operator) ?? d.Operator),
        d.Line, d.Destination, d.Scheduled, d.Expected,
        d.Source == EtaSource.Live ? "live" : "schedule",
        d.LastSeenSeconds, d.UncertaintySeconds);
}
