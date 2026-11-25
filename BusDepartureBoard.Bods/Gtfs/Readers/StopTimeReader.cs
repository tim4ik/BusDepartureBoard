using System.IO.Compression;
using BusDepartureBoard.Domain;

namespace BusDepartureBoard.Bods.Gtfs.Readers;

/// <summary>
/// stop_times.txt is 700 MB for Yorkshire, so it is read twice with span lookups rather than held in memory: once to
/// find the trips that touch the scope box, once to collect the rows of the trips that are kept.
/// </summary>
internal static class StopTimeReader
{
    /// <summary>Pass 1: sets <see cref="TripFacts.TouchesScope"/> on every trip that calls at a scope stop.</summary>
    public static void MarkTripsTouchingScope(
        ZipArchive zip,
        Dictionary<string, TripFacts> trips,
        HashSet<string> scopeStops,
        GtfsLoadStats stats,
        CancellationToken ct)
    {
        var scope = scopeStops.GetAlternateLookup<ReadOnlySpan<char>>();
        var tripLookup = trips.GetAlternateLookup<ReadOnlySpan<char>>();

        using var table = GtfsTable.OpenRequired(zip, "stop_times.txt");
        var tripCol = table.RequiredColumn("trip_id", "stop_times.txt");
        var stopCol = table.RequiredColumn("stop_id", "stop_times.txt");

        while (table.Read(ct))
        {
            if (scope.Contains(table.Span(stopCol)) && tripLookup.TryGetValue(table.Span(tripCol), out var trip))
            {
                trip.TouchesScope = true;
            }
        }

        stats.StopTimeRows = table.RowCount;
    }

    /// <summary>Pass 2: fills <see cref="GtfsTripRecord.Rows"/> of the kept trips, including their out-of-box stops.</summary>
    public static void ReadKeptRows(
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
        var timepointCol = table.Column("timepoint");

        while (table.Read(ct))
        {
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

            // GTFS default when the column or value is absent: timepoint = 1 (times are exact).
            var timepointText = table.Span(timepointCol).Trim();
            var isTimepoint = timepointText.IsEmpty || timepointText is not "0";

            // pickup_type 1 is "no pickup". 2 (phone the agency) and 3 (arrange with the driver) are still real
            // departures a passenger can board, so they stay on the board.
            trip.Rows.Add(new RawStopTime(stopId, sequence, arrival, departure, CanBoard: pickup != 1, isTimepoint));
        }
    }
}
