using BusDepartureBoard.Domain;
using BusDepartureBoard.Engine.Prediction;
using BusDepartureBoard.Engine.Publishing;
using Microsoft.Net.Http.Headers;

namespace BusDepartureBoard.ApiService.Endpoints;

/// <summary>Stop search and the departure board for one stop.</summary>
internal static class StopEndpoints
{
    private const int DefaultWindowMinutes = 60;

    public static void Map(RouteGroupBuilder v1)
    {
        v1.MapGet("/stops/{atco}/departures", GetDepartures).WithName("GetDepartures");
        v1.MapGet("/stops", SearchStops).WithName("SearchStops");
    }

    private static IResult GetDepartures(
        string atco, int? window, HttpContext http, SnapshotHolder snapshots, NetworkHolder networks, TimeProvider time,
        PredictionOptions predictionOptions)
    {
        var snapshot = snapshots.Current;
        var etag = new EntityTagHeaderValue($"\"{snapshot.Generation}\"");
        if (http.Request.GetTypedHeaders().IfNoneMatch.Any(t => t.Compare(etag, useStrongComparison: true)))
        {
            return Results.StatusCode(StatusCodes.Status304NotModified);
        }

        http.Response.GetTypedHeaders().ETag = etag;
        // The snapshot holds nothing beyond the board horizon, so a larger window is clamped (quietly, to keep old clients working).
        // A horizon under a minute still allows a one-minute window (Clamp throws when its upper bound is below the lower).
        var minutes = Math.Clamp(
            window ?? DefaultWindowMinutes, 1, Math.Max(1, (int)predictionOptions.BoardHorizon.TotalMinutes));
        var until = time.GetUtcNow().AddMinutes(minutes);
        var network = networks.Current;
        var departures = snapshot.DeparturesByStop.TryGetValue(atco, out var list)
            ? list.Where(d => d.Expected <= until)
                .Select(d => ToDto(d, network, predictionOptions.LateGrace))
                .OrderBy(d => d.Expected).ThenBy(d => d.TripId, StringComparer.Ordinal)
                .ToArray()
            : [];
        return Results.Ok(departures);
    }

    private static IResult SearchStops(string? q, string? near, NetworkHolder networks)
    {
        // Only stops inside the scope box: the network also holds the out-of-box stops of whole trips.
        var stops = networks.Current?.GetScopeStops() ?? [];

        if (!string.IsNullOrWhiteSpace(q))
        {
            // The name, or what tells stops of one name apart: the sign's indicator, the street, the locality.
            stops = stops
                .Where(s =>
                    s.Name.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                    s.AtcoCode.Equals(q, StringComparison.OrdinalIgnoreCase) ||
                    s.Street?.Contains(q, StringComparison.OrdinalIgnoreCase) == true ||
                    s.Indicator?.Contains(q, StringComparison.OrdinalIgnoreCase) == true ||
                    s.Locality?.Contains(q, StringComparison.OrdinalIgnoreCase) == true)
                // Stops of one name come out in a steady order: by indicator, so "Stop RA" comes before "Stop RB".
                .OrderBy(s => s.Name, StringComparer.OrdinalIgnoreCase)
                .ThenBy(s => s.Indicator, StringComparer.OrdinalIgnoreCase)
                .ThenBy(s => s.AtcoCode, StringComparer.Ordinal);
        }
        else if (QueryParsing.TryParseLatLon(near, out var lat, out var lon))
        {
            // Squared planar distance is enough for ranking at city scale.
            var cosLat = Math.Cos(lat * Math.PI / 180);
            stops = stops.OrderBy(s => Math.Pow(s.Lat - lat, 2) + Math.Pow((s.Lon - lon) * cosLat, 2));
        }

        return Results.Ok(stops.Select(s => new StopDto(s.AtcoCode, s.Name, s.Lat, s.Lon, s.Indicator, s.Street, s.Bearing, s.Locality)));
    }

    private static DepartureDto ToDto(Departure d, Network? network, TimeSpan lateGrace) => new(
        d.TripId,
        new OperatorDto(d.Operator, network?.OperatorName(d.Operator) ?? d.Operator),
        d.Line, d.Destination, d.Scheduled, ShownExpected(d, lateGrace),
        d.Source switch { EtaSource.Live => "live", EtaSource.Inferred => "inferred", _ => "schedule" },
        d.LastSeenSeconds, d.UncertaintySeconds);

    /// <summary>
    /// The expected time a client should show. A live or inferred bus no more than <paramref name="lateGrace"/> late shows its
    /// scheduled time, because a delay that small is likely to be caught up. An early bus keeps its real time: showing the
    /// schedule for it would make riders miss it.
    /// </summary>
    internal static DateTimeOffset ShownExpected(Departure d, TimeSpan lateGrace) =>
        d.Source != EtaSource.Schedule && d.Expected > d.Scheduled && d.Expected - d.Scheduled <= lateGrace
            ? d.Scheduled
            : d.Expected;
}
