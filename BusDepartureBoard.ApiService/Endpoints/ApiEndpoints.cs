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
            SnapshotHolder snapshots, NetworkHolder networks, TimeProvider time) =>
        {
            var snapshot = snapshots.Current;
            var etag = new EntityTagHeaderValue($"\"{snapshot.Generation}\"");
            if (http.Request.GetTypedHeaders().IfNoneMatch.Any(t => t.Compare(etag, useStrongComparison: true)))
            {
                return Results.StatusCode(StatusCodes.Status304NotModified);
            }

            http.Response.GetTypedHeaders().ETag = etag;
            var until = time.GetUtcNow().AddMinutes(Math.Clamp(window ?? 60, 1, 180));
            var operators = networks.Current?.Operators;
            var departures = snapshot.DeparturesByStop.TryGetValue(atco, out var list)
                ? list.Where(d => d.Expected <= until).OrderBy(d => d.Expected).Select(d => ToDto(d, operators)).ToArray()
                : [];
            return Results.Ok(departures);
        }).WithName("GetDepartures");

        v1.MapGet("/stops", (string? q, string? near, NetworkHolder networks) =>
        {
            // Only stops inside the scope box: the network also holds the out-of-box stops of whole trips.
            var network = networks.Current;
            var stops = network is null
                ? Enumerable.Empty<Stop>()
                : network.ScopeStops.Select(a => network.Stops[a]);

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

            return Results.Ok(stops.Select(s => new StopDto(s.AtcoCode, s.Name, s.Lat, s.Lon)));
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
                gtfsFileDate = networks.Current?.SourceFileDate,
            });
        }).WithName("Healthz");

        // Dev only: the schedule half of a board for a whole service day, to compare with a published timetable.
        // The live endpoint caps at 180 minutes and its snapshot stays empty until Block 5.
        if (app.ServiceProvider.GetRequiredService<IHostEnvironment>().IsDevelopment())
        {
            v1.MapGet("/stops/{atco}/timetable", (string atco, string? date, NetworkHolder networks, TimeZoneInfo zone) =>
            {
                var network = networks.Current;
                if (network is null || !network.Stops.ContainsKey(atco))
                {
                    return Results.NotFound();
                }

                var day = network.ServiceDate;
                if (date is not null && !DateOnly.TryParseExact(date, "yyyy-MM-dd", out day))
                {
                    return Results.BadRequest("date must be yyyy-MM-dd.");
                }

                // The network holds the previous day's tail and the next day's early runs, but only that.
                if (day != network.ServiceDate)
                {
                    return Results.BadRequest($"The loaded network is for {network.ServiceDate:yyyy-MM-dd}; restart to load another date.");
                }

                // The clock day: after-midnight trips of the day before belong to it, its own late trips spill into the next.
                var from = new ServiceTime(day, 0).ToUtc(zone);
                var to = new ServiceTime(day.AddDays(1), 0).ToUtc(zone);
                var rows = network.ScheduledDepartures(atco, from, to).Select(d => new
                {
                    time = TimeZoneInfo.ConvertTime(d.At, zone).ToString("HH:mm", System.Globalization.CultureInfo.InvariantCulture),
                    scheduled = d.At,
                    line = d.Trip.Line,
                    @operator = new OperatorDto(d.Trip.Operator,
                        network.Operators.GetValueOrDefault(d.Trip.Operator, d.Trip.Operator)),
                    destination = d.Trip.Headsign,
                    tripId = d.Trip.TripId,
                    serviceDate = d.Trip.ServiceDate,
                }).ToArray();
                return Results.Ok(new { stop = network.Stops[atco], date = day, count = rows.Length, departures = rows });
            }).WithName("GetTimetable");
        }

        return app;
    }

    private static DepartureDto ToDto(Departure d, IReadOnlyDictionary<string, string>? operators) => new(
        d.TripId,
        new OperatorDto(d.Operator, operators?.GetValueOrDefault(d.Operator) ?? d.Operator),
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
