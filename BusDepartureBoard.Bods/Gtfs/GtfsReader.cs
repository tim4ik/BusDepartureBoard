using System.IO.Compression;
using BusDepartureBoard.Bods.Gtfs.Readers;
using BusDepartureBoard.Domain;

namespace BusDepartureBoard.Bods.Gtfs;

/// <summary>
/// Streams a GTFS zip into a <see cref="GtfsFeed"/> without extracting it. The regional Yorkshire file is about 1.5 GB
/// unzipped, so stop_times and shapes are read with span lookups and nothing is kept for trips that are not needed.
/// Each table has its own reader under <c>Readers/</c>; this class only decides the order and what carries forward.
/// </summary>
internal static class GtfsReader
{
    public static GtfsFeed Read(
        ZipArchive zip,
        ServiceWindow window,
        BoundingBox box,
        ISet<string>? allowedOperators,
        CancellationToken ct)
    {
        var stats = new GtfsLoadStats();

        // 1. Which services run in the window.
        var calendar = ServiceCalendar.Load(zip, window.Dates);

        // 2. Operators and routes, then trips for active services.
        var agencies = OperatorReader.ReadAgencies(zip);
        var routes = OperatorReader.ReadRoutes(zip, agencies);
        var trips = TripReader.Read(zip, routes, calendar, window, allowedOperators, stats, ct);

        // 3. Stops, all in memory.
        var (stops, scopeStops) = StopReader.Read(zip, box);

        // 4. stop_times pass 1: which trips touch the box.
        StopTimeReader.MarkTripsTouchingScope(zip, trips, scopeStops, stats, ct);
        stats.RecordScopeServices(trips.Values, calendar, window.Current);
        var kept = trips.Values.Select(t => t.KeptRecord).OfType<GtfsTripRecord>().ToList();

        // 5. stop_times pass 2: the rows of those trips, whole trips (their out-of-box stops too).
        StopTimeReader.ReadKeptRows(zip, kept, stops, stats, ct);

        // 6. Shapes for the kept trips only.
        var shapes = ShapeReader.Read(zip, kept.Select(t => t.ShapeId).Where(s => !string.IsNullOrEmpty(s))!, ct);

        return new GtfsFeed
        {
            FileDate = FeedInfoReader.ReadFileDate(zip),
            Operators = OperatorReader.NamesByNoc(agencies),
            Stops = stops,
            ScopeStops = scopeStops,
            Calendar = calendar,
            Trips = kept,
            Shapes = shapes,
            Stats = stats,
        };
    }
}
