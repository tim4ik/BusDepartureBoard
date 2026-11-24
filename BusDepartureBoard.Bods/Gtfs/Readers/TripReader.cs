using System.IO.Compression;

namespace BusDepartureBoard.Bods.Gtfs;

/// <summary>trips.txt: every trip of an in-scope operator, with detail kept only for those that run in the window.</summary>
internal static class TripReader
{
    public static Dictionary<string, TripFacts> Read(
        ZipArchive zip,
        Dictionary<string, Route> routes,
        ServiceCalendar calendar,
        ServiceWindow window,
        ISet<string>? allowedOperators,
        GtfsLoadStats stats,
        CancellationToken ct)
    {
        var trips = new Dictionary<string, TripFacts>(StringComparer.Ordinal);
        var activeByService = new Dictionary<string, bool>(StringComparer.Ordinal);
        var windowDates = window.Dates;

        using var table = GtfsTable.OpenRequired(zip, "trips.txt");
        var tripId = table.RequiredColumn("trip_id", "trips.txt");
        var routeId = table.RequiredColumn("route_id", "trips.txt");
        var serviceId = table.RequiredColumn("service_id", "trips.txt");
        var headsign = table.Column("trip_headsign");
        var direction = table.Column("direction_id");
        var block = table.Column("block_id");
        var shape = table.Column("shape_id");
        var journeyCode = table.Column("vehicle_journey_code");

        while (table.Read(ct))
        {
            stats.TripsInFile++;
            if (!routes.TryGetValue(table.Text(routeId), out var route) ||
                (allowedOperators is not null && !allowedOperators.Contains(route.Operator)))
            {
                continue;
            }

            var service = table.Text(serviceId);
            if (!activeByService.TryGetValue(service, out var active))
            {
                active = windowDates.Any(d => calendar.IsActive(service, d));
                activeByService[service] = active;
            }

            var id = table.Text(tripId);
            // Detail is kept only for trips that can be loaded; the others only feed the freshness checks.
            trips[id] = new TripFacts
            {
                ServiceId = service,
                Operator = route.Operator,
                Record = active
                    ? new GtfsTripRecord
                    {
                        TripId = id,
                        ServiceId = service,
                        Operator = route.Operator,
                        Line = route.Line,
                        Headsign = table.Text(headsign).Trim(),
                        DirectionId = NullIfBlank(table.Text(direction)),
                        BlockId = NullIfBlank(table.Text(block)),
                        ShapeId = NullIfBlank(table.Text(shape)),
                        VehicleJourneyCode = NullIfBlank(table.Text(journeyCode)),
                    }
                    : null,
            };
        }

        return trips;
    }

    private static string? NullIfBlank(string text) => string.IsNullOrWhiteSpace(text) ? null : text.Trim();
}
