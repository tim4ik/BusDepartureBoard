using System.Globalization;
using BusDepartureBoard.Domain;
using BusDepartureBoard.Engine.Publishing;

namespace BusDepartureBoard.ApiService.Endpoints;

/// <summary>Development-only endpoints for checking the loaded data by hand.</summary>
internal static class DevEndpoints
{
    // The schedule half of a board for a whole service day, to compare with a published timetable. The live endpoint only
    // reaches PredictionOptions.BoardHorizon ahead.
    public static void Map(RouteGroupBuilder v1) =>
        v1.MapGet("/stops/{atco}/timetable", GetTimetable).WithName("GetTimetable");

    private static IResult GetTimetable(string atco, string? date, NetworkHolder networks, TimeZoneInfo zone)
    {
        // Only scope stops have a schedule; the network also holds the out-of-box stops of whole trips.
        var network = networks.Current;
        if (network is null || !network.ScopeStops.Contains(atco))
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
        var (from, to) = ServiceTime.ClockDay(day, zone);
        var rows = network.ScheduledDepartures(atco, from, to)
            .Select(d => new TimetableRowDto(
                Time: TimeZoneInfo.ConvertTime(d.At, zone).ToString("HH:mm", CultureInfo.InvariantCulture),
                Scheduled: d.At,
                Line: d.Trip.Line,
                Operator: new OperatorDto(d.Trip.Operator, network.OperatorName(d.Trip.Operator)),
                Destination: d.Trip.Headsign,
                TripId: d.Trip.TripId,
                ServiceDate: d.Trip.ServiceDate))
            .ToArray();
        return Results.Ok(new TimetableDto(StopDto.From(network.Stops[atco]), day, rows.Length, rows));
    }
}
