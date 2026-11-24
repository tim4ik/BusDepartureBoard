using System.IO.Compression;
using BusDepartureBoard.Domain;

namespace BusDepartureBoard.Bods.Gtfs;

/// <summary>
/// Streams a GTFS zip into a <see cref="GtfsFeed"/> without extracting it. The regional Yorkshire file is about 1.5 GB
/// unzipped, so stop_times and shapes are read with span lookups and nothing is kept for trips that are not needed.
/// </summary>
internal static class GtfsReader
{
    private const int CancelCheckEvery = 1 << 16;
    private static readonly TimeSpan EndingSoonWindow = TimeSpan.FromDays(7);

    public static GtfsFeed Read(
        ZipArchive zip,
        DateOnly serviceDate,
        IReadOnlyList<DateOnly> window,
        BoundingBox box,
        ISet<string>? allowedOperators,
        CancellationToken ct)
    {
        var stats = new GtfsLoadStats();

        // 1. Which services run in the window.
        var calendar = ServiceCalendar.Load(zip, window);

        // 2. Operators and routes, then trips for active services.
        var agencies = ReadAgencies(zip);
        var routes = ReadRoutes(zip, agencies);
        var trips = ReadTrips(zip, routes, calendar, window, allowedOperators, stats, ct);

        // 3. Stops, all in memory.
        var (stops, scopeStops) = ReadStops(zip, box);

        // 4. stop_times pass 1: which trips touch the box.
        MarkTripsTouchingScope(zip, trips, scopeStops, stats, ct);

        var scopeServices = new Dictionary<string, DateOnly?>(StringComparer.Ordinal);
        foreach (var trip in trips.Values)
        {
            if (!trip.TouchesScope)
            {
                continue;
            }

            stats.OperatorsWithScopeTrips.Add(trip.Operator);
            scopeServices.TryAdd(trip.ServiceId, calendar.EndDate(trip.ServiceId));
        }

        var weekOut = serviceDate.AddDays((int)EndingSoonWindow.TotalDays);
        stats.ScopeServices = scopeServices.Count(kv => kv.Value is null || kv.Value >= serviceDate);
        stats.ScopeServicesEndingSoon = scopeServices.Count(kv => kv.Value is { } end && end >= serviceDate && end <= weekOut);

        var kept = trips.Values.Where(t => t.Active && t.TouchesScope).ToList();

        // 5. stop_times pass 2: the rows of those trips, whole trips (their out-of-box stops too).
        ReadKeptStopTimes(zip, kept, stops, stats, ct);

        // 6. Shapes for the kept trips only.
        var shapes = ReadShapes(zip, kept.Select(t => t.ShapeId).Where(s => !string.IsNullOrEmpty(s))!, ct);

        var (fileDate, _) = ReadFeedInfo(zip);

        return new GtfsFeed
        {
            FileDate = fileDate ?? FileDateFromEntries(zip),
            Operators = agencies.Values
                .GroupBy(a => a.Noc, StringComparer.Ordinal)
                .ToDictionary(g => g.Key, g => g.First().Name, StringComparer.Ordinal),
            Stops = stops,
            ScopeStops = scopeStops,
            Calendar = calendar,
            Trips = kept,
            Shapes = shapes,
            Stats = stats,
        };
    }

    private sealed record Agency(string Noc, string Name);

    private sealed record Route(string Operator, string Line);

    private static Dictionary<string, Agency> ReadAgencies(ZipArchive zip)
    {
        var agencies = new Dictionary<string, Agency>(StringComparer.Ordinal);
        using var table = GtfsTable.OpenRequired(zip, "agency.txt");
        var id = table.Column("agency_id");
        var name = table.Column("agency_name");
        var noc = table.Column("agency_noc");
        while (table.Read())
        {
            var agencyId = table.Text(id).Trim();
            // The NOC is what SIRI calls OperatorRef. BODS exports it as agency_noc; fall back to the agency id.
            var code = table.Text(noc).Trim();
            if (code.Length == 0)
            {
                code = agencyId;
            }

            var agencyName = table.Text(name).Trim();
            agencies[agencyId] = new Agency(code, agencyName.Length == 0 ? code : agencyName);
        }

        return agencies;
    }

    private static Dictionary<string, Route> ReadRoutes(ZipArchive zip, Dictionary<string, Agency> agencies)
    {
        var routes = new Dictionary<string, Route>(StringComparer.Ordinal);
        using var table = GtfsTable.OpenRequired(zip, "routes.txt");
        var id = table.RequiredColumn("route_id", "routes.txt");
        var agency = table.Column("agency_id");
        var shortName = table.Column("route_short_name");
        var longName = table.Column("route_long_name");
        var onlyAgency = agencies.Count == 1 ? agencies.Values.First() : null;
        while (table.Read())
        {
            var agencyId = table.Text(agency).Trim();
            var found = agencies.TryGetValue(agencyId, out var a) ? a : onlyAgency;
            if (found is null)
            {
                continue;
            }

            var line = table.Text(shortName).Trim();
            if (line.Length == 0)
            {
                line = table.Text(longName).Trim();
            }

            routes[table.Text(id)] = new Route(found.Noc, line);
        }

        return routes;
    }

    private static Dictionary<string, GtfsTripRecord> ReadTrips(
        ZipArchive zip,
        Dictionary<string, Route> routes,
        ServiceCalendar calendar,
        IReadOnlyList<DateOnly> window,
        ISet<string>? allowedOperators,
        GtfsLoadStats stats,
        CancellationToken ct)
    {
        var trips = new Dictionary<string, GtfsTripRecord>(StringComparer.Ordinal);
        var activeByService = new Dictionary<string, bool>(StringComparer.Ordinal);

        using var table = GtfsTable.OpenRequired(zip, "trips.txt");
        var tripId = table.RequiredColumn("trip_id", "trips.txt");
        var routeId = table.RequiredColumn("route_id", "trips.txt");
        var serviceId = table.RequiredColumn("service_id", "trips.txt");
        var headsign = table.Column("trip_headsign");
        var direction = table.Column("direction_id");
        var block = table.Column("block_id");
        var shape = table.Column("shape_id");
        var journeyCode = table.Column("vehicle_journey_code");

        var n = 0;
        while (table.Read())
        {
            if (++n % CancelCheckEvery == 0)
            {
                ct.ThrowIfCancellationRequested();
            }

            stats.TripsInFile++;
            if (!routes.TryGetValue(table.Text(routeId), out var route) ||
                (allowedOperators is not null && !allowedOperators.Contains(route.Operator)))
            {
                continue;
            }

            var service = table.Text(serviceId);
            if (!activeByService.TryGetValue(service, out var active))
            {
                active = window.Any(d => calendar.IsActive(service, d));
                activeByService[service] = active;
            }

            var id = table.Text(tripId);
            // Detail is kept only for trips that can be loaded; the others only feed the freshness checks.
            trips[id] = new GtfsTripRecord
            {
                TripId = id,
                ServiceId = service,
                Operator = route.Operator,
                Line = route.Line,
                Active = active,
                Headsign = active ? table.Text(headsign).Trim() : "",
                DirectionId = active ? NullIfBlank(table.Text(direction)) : null,
                BlockId = active ? NullIfBlank(table.Text(block)) : null,
                ShapeId = active ? NullIfBlank(table.Text(shape)) : null,
                VehicleJourneyCode = active ? NullIfBlank(table.Text(journeyCode)) : null,
            };
        }

        return trips;
    }

    private static (Dictionary<string, Stop> Stops, HashSet<string> Scope) ReadStops(ZipArchive zip, BoundingBox box)
    {
        var stops = new Dictionary<string, Stop>(StringComparer.Ordinal);
        var scope = new HashSet<string>(StringComparer.Ordinal);
        using var table = GtfsTable.OpenRequired(zip, "stops.txt");
        var id = table.RequiredColumn("stop_id", "stops.txt");
        var name = table.Column("stop_name");
        var latCol = table.RequiredColumn("stop_lat", "stops.txt");
        var lonCol = table.RequiredColumn("stop_lon", "stops.txt");
        var locationType = table.Column("location_type");
        while (table.Read())
        {
            if (!GtfsFormat.TryParseDouble(table.Span(latCol), out var lat) ||
                !GtfsFormat.TryParseDouble(table.Span(lonCol), out var lon))
            {
                continue;
            }

            var stopId = table.Text(id).Trim();
            stops[stopId] = new Stop(stopId, table.Text(name).Trim(), lat, lon);

            var type = table.Span(locationType).Trim();
            var isBoardingStop = type.IsEmpty || type is "0";
            if (isBoardingStop && lat >= box.MinLat && lat <= box.MaxLat && lon >= box.MinLon && lon <= box.MaxLon)
            {
                scope.Add(stopId);
            }
        }

        return (stops, scope);
    }

    private static void MarkTripsTouchingScope(
        ZipArchive zip,
        Dictionary<string, GtfsTripRecord> trips,
        HashSet<string> scopeStops,
        GtfsLoadStats stats,
        CancellationToken ct)
    {
        var scope = scopeStops.GetAlternateLookup<ReadOnlySpan<char>>();
        var tripLookup = trips.GetAlternateLookup<ReadOnlySpan<char>>();

        using var table = GtfsTable.OpenRequired(zip, "stop_times.txt");
        var tripCol = table.RequiredColumn("trip_id", "stop_times.txt");
        var stopCol = table.RequiredColumn("stop_id", "stop_times.txt");

        var n = 0;
        while (table.Read())
        {
            if (++n % CancelCheckEvery == 0)
            {
                ct.ThrowIfCancellationRequested();
            }

            if (scope.Contains(table.Span(stopCol)) && tripLookup.TryGetValue(table.Span(tripCol), out var trip))
            {
                trip.TouchesScope = true;
            }
        }

        stats.StopTimeRows = n;
    }

    private static void ReadKeptStopTimes(
        ZipArchive zip,
        List<GtfsTripRecord> kept,
        Dictionary<string, Stop> stops,
        GtfsLoadStats stats,
        CancellationToken ct)
    {
        var keptById = kept.ToDictionary(t => t.TripId, StringComparer.Ordinal);
        var tripLookup = keptById.GetAlternateLookup<ReadOnlySpan<char>>();
        var stopLookup = stops.GetAlternateLookup<ReadOnlySpan<char>>();

        using var table = GtfsTable.OpenRequired(zip, "stop_times.txt");
        var tripCol = table.RequiredColumn("trip_id", "stop_times.txt");
        var stopCol = table.RequiredColumn("stop_id", "stop_times.txt");
        var seqCol = table.RequiredColumn("stop_sequence", "stop_times.txt");
        var arrivalCol = table.Column("arrival_time");
        var departureCol = table.Column("departure_time");
        var pickupCol = table.Column("pickup_type");
        var dropOffCol = table.Column("drop_off_type");
        var timepointCol = table.Column("timepoint");

        var n = 0;
        while (table.Read())
        {
            if (++n % CancelCheckEvery == 0)
            {
                ct.ThrowIfCancellationRequested();
            }

            if (!tripLookup.TryGetValue(table.Span(tripCol), out var trip))
            {
                continue;
            }

            if (!stopLookup.TryGetValue(table.Span(stopCol), out var stopId, out _))
            {
                stats.UnknownStopRows++;
                continue;
            }

            if (!GtfsFormat.TryParseInt(table.Span(seqCol), out var sequence))
            {
                continue;
            }

            var arrival = GtfsFormat.TryParseTime(table.Span(arrivalCol), out var a) ? a : -1;
            var departure = GtfsFormat.TryParseTime(table.Span(departureCol), out var d) ? d : -1;
            var pickup = GtfsFormat.TryParseInt(table.Span(pickupCol), out var p) ? p : 0;
            var dropOff = GtfsFormat.TryParseInt(table.Span(dropOffCol), out var o) ? o : 0;

            // GTFS default when the column or value is absent: timepoint = 1 (times are exact).
            var timepointText = table.Span(timepointCol).Trim();
            var isTimepoint = timepointText.IsEmpty || timepointText is not "0";

            trip.Rows.Add(new RawStopTime(stopId, sequence, arrival, departure, pickup, dropOff, isTimepoint));
        }
    }

    private static Dictionary<string, (double Lat, double Lon)[]> ReadShapes(
        ZipArchive zip, IEnumerable<string> shapeIds, CancellationToken ct)
    {
        var needed = new Dictionary<string, List<(int Seq, double Lat, double Lon)>>(StringComparer.Ordinal);
        foreach (var id in shapeIds)
        {
            needed.TryAdd(id, []);
        }

        var result = new Dictionary<string, (double, double)[]>(StringComparer.Ordinal);
        if (needed.Count == 0)
        {
            return result;
        }

        using var table = GtfsTable.Open(zip, "shapes.txt");
        if (table is null)
        {
            return result;
        }

        var lookup = needed.GetAlternateLookup<ReadOnlySpan<char>>();
        var idCol = table.RequiredColumn("shape_id", "shapes.txt");
        var latCol = table.RequiredColumn("shape_pt_lat", "shapes.txt");
        var lonCol = table.RequiredColumn("shape_pt_lon", "shapes.txt");
        var seqCol = table.RequiredColumn("shape_pt_sequence", "shapes.txt");

        var n = 0;
        while (table.Read())
        {
            if (++n % CancelCheckEvery == 0)
            {
                ct.ThrowIfCancellationRequested();
            }

            if (lookup.TryGetValue(table.Span(idCol), out var points) &&
                GtfsFormat.TryParseInt(table.Span(seqCol), out var seq) &&
                GtfsFormat.TryParseDouble(table.Span(latCol), out var lat) &&
                GtfsFormat.TryParseDouble(table.Span(lonCol), out var lon))
            {
                points.Add((seq, lat, lon));
            }
        }

        foreach (var (id, points) in needed)
        {
            if (points.Count < 2)
            {
                continue; // a one-point shape is no use; the pattern falls back to straight lines between stops
            }

            points.Sort((x, y) => x.Seq.CompareTo(y.Seq));
            var line = new List<(double, double)>(points.Count);
            foreach (var (_, lat, lon) in points)
            {
                // The feed repeats points; drop consecutive duplicates.
                if (line.Count == 0 || line[^1] != (lat, lon))
                {
                    line.Add((lat, lon));
                }
            }

            if (line.Count >= 2)
            {
                result[id] = [.. line];
            }
        }

        return result;
    }

    private static (DateOnly? FileDate, string? Version) ReadFeedInfo(ZipArchive zip)
    {
        using var table = GtfsTable.Open(zip, "feed_info.txt");
        if (table is null || !table.Read())
        {
            return (null, null);
        }

        // BODS writes feed_version as YYYYMMDD_HHMMSS: the date the export was produced.
        var version = table.Text(table.Column("feed_version")).Trim();
        return version.Length >= 8 && GtfsFormat.TryParseDate(version.AsSpan(0, 8), out var date)
            ? (date, version)
            : (null, version.Length == 0 ? null : version);
    }

    private static DateOnly? FileDateFromEntries(ZipArchive zip) =>
        zip.Entries.Count == 0
            ? null
            : DateOnly.FromDateTime(zip.Entries.Max(e => e.LastWriteTime.DateTime));

    private static string? NullIfBlank(string text) => string.IsNullOrWhiteSpace(text) ? null : text.Trim();
}
