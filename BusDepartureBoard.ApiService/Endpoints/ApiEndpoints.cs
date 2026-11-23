using BusDepartureBoard.Domain;
using BusDepartureBoard.Engine;
using Microsoft.Net.Http.Headers;

namespace BusDepartureBoard.ApiService.Endpoints;

public sealed record OperatorDto(string Noc, string Name);

public sealed record DepartureDto(
    string TripId,
    OperatorDto Operator,
    string Line,
    string? Destination,
    DateTimeOffset Scheduled,
    DateTimeOffset Expected,
    string Source,
    int? LastSeenSeconds,
    double? UncertaintySeconds);

public sealed record StopDto(string Atco, string Name, double Lat, double Lon);

/// <summary>Read-only API over the current snapshot. Times are UTC ISO 8601; the client formats them.</summary>
public static class ApiEndpoints
{
    public static IEndpointRouteBuilder MapBusEtaApi(this IEndpointRouteBuilder app)
    {
        var v1 = app.MapGroup("/v1");

        v1.MapGet("/stops/{atco}/departures", (string atco, int? window, HttpContext http,
            SnapshotHolder snapshots, TimeProvider time) =>
        {
            var snapshot = snapshots.Current;
            var etag = new EntityTagHeaderValue($"\"{snapshot.Generation}\"");
            if (http.Request.GetTypedHeaders().IfNoneMatch.Any(t => t.Compare(etag, useStrongComparison: true)))
            {
                return Results.StatusCode(StatusCodes.Status304NotModified);
            }

            http.Response.GetTypedHeaders().ETag = etag;
            var until = time.GetUtcNow().AddMinutes(Math.Clamp(window ?? 60, 1, 180));
            var departures = snapshot.DeparturesByStop.TryGetValue(atco, out var list)
                ? list.Where(d => d.Expected <= until).OrderBy(d => d.Expected).Select(ToDto).ToArray()
                : [];
            return Results.Ok(departures);
        }).WithName("GetDepartures");

        v1.MapGet("/stops", (string? q, string? near, NetworkHolder networks) =>
        {
            var stops = networks.Current?.Stops.Values ?? Enumerable.Empty<Stop>();

            if (!string.IsNullOrWhiteSpace(q))
            {
                stops = stops.Where(s =>
                    s.Name.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                    s.AtcoCode.Equals(q, StringComparison.OrdinalIgnoreCase));
            }
            else if (TryParseLatLon(near, out var lat, out var lon))
            {
                // Squared planar distance is enough for ranking at city scale.
                var cosLat = Math.Cos(lat * Math.PI / 180);
                stops = stops.OrderBy(s => Math.Pow(s.Lat - lat, 2) + Math.Pow((s.Lon - lon) * cosLat, 2));
            }

            return Results.Ok(stops.Take(20).Select(s => new StopDto(s.AtcoCode, s.Name, s.Lat, s.Lon)));
        }).WithName("SearchStops");

        // bbox is west,south,east,north (minLon,minLat,maxLon,maxLat), the GeoJSON convention.
        v1.MapGet("/vehicles", (string? bbox, SnapshotHolder snapshots) =>
        {
            var vehicles = snapshots.Current.Vehicles.AsEnumerable();
            if (TryParseBbox(bbox, out var w, out var s, out var e, out var n))
            {
                vehicles = vehicles.Where(v => v.Lon >= w && v.Lon <= e && v.Lat >= s && v.Lat <= n);
            }

            return Results.Ok(new
            {
                type = "FeatureCollection",
                features = vehicles.Select(v => new
                {
                    type = "Feature",
                    geometry = new { type = "Point", coordinates = new[] { v.Lon, v.Lat } },
                    properties = new
                    {
                        @operator = v.Vehicle.Operator,
                        vehicle = v.Vehicle.VehicleRef,
                        line = v.Line,
                        bearing = v.Bearing,
                        state = v.State.ToString().ToLowerInvariant(),
                    },
                }),
            });
        }).WithName("GetVehicles");

        app.MapGet("/healthz", (SnapshotHolder snapshots, NetworkHolder networks, FeedStatus feed) =>
        {
            var snapshot = snapshots.Current;
            var vehicles = snapshot.Vehicles.Count;
            var feedStatus = feed.Current;
            var matched = snapshot.Vehicles.Count(v => v.State == TrackState.Matched);
            return Results.Ok(new
            {
                generation = snapshot.Generation,
                lastTick = snapshot.Generation == 0 ? null : (DateTimeOffset?)snapshot.GeneratedAt,
                feedLagSeconds = snapshot.FeedLag?.TotalSeconds,
                vehicles,
                matchedRatio = vehicles == 0 ? (double?)null : (double)matched / vehicles,
                feed = new
                {
                    lastFetch = feedStatus.LastFetchAt,
                    lastSuccess = feedStatus.LastSuccessAt,
                    lastHttpStatus = feedStatus.LastHttpStatus,
                    lastError = feedStatus.LastError,
                    consecutiveFailures = feedStatus.ConsecutiveFailures,
                },
                networkVersion = networks.Current?.Version,
                networkServiceDate = networks.Current?.ServiceDate,
                // TODO: GTFS file date, once the loader reads it.
            });
        }).WithName("Healthz");

        return app;
    }

    private static DepartureDto ToDto(Departure d) => new(
        d.TripId,
        new OperatorDto(d.Operator, d.Operator), // TODO: operator name lookup (NOC -> name).
        d.Line, d.Destination, d.Scheduled, d.Expected,
        d.Source == EtaSource.Live ? "live" : "schedule",
        d.LastSeenSeconds, d.UncertaintySeconds);

    private static bool TryParseLatLon(string? s, out double lat, out double lon)
    {
        lat = lon = 0;
        var parts = s?.Split(',');
        return parts is { Length: 2 }
            && double.TryParse(parts[0], System.Globalization.CultureInfo.InvariantCulture, out lat)
            && double.TryParse(parts[1], System.Globalization.CultureInfo.InvariantCulture, out lon);
    }

    private static bool TryParseBbox(string? s, out double w, out double south, out double e, out double n)
    {
        w = south = e = n = 0;
        var parts = s?.Split(',');
        var ci = System.Globalization.CultureInfo.InvariantCulture;
        return parts is { Length: 4 }
            && double.TryParse(parts[0], ci, out w) && double.TryParse(parts[1], ci, out south)
            && double.TryParse(parts[2], ci, out e) && double.TryParse(parts[3], ci, out n);
    }
}
