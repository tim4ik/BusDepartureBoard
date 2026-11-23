namespace BusDepartureBoard.Domain;

/// <summary>
/// A timetable time: seconds counted from noon minus 12 hours, local time, on a service date. Trips past midnight
/// (GTFS times above 24:00) and clock changes resolve correctly because the offset is applied to the local-noon
/// instant. Conversion goes through one time zone (Europe/London in production) and is covered by its own tests.
/// </summary>
public readonly record struct ServiceTime(DateOnly ServiceDate, int Seconds)
{
    public DateTimeOffset ToUtc(TimeZoneInfo zone)
    {
        var localNoon = ServiceDate.ToDateTime(new TimeOnly(12, 0), DateTimeKind.Unspecified);
        var noonUtc = TimeZoneInfo.ConvertTimeToUtc(localNoon, zone);
        return new DateTimeOffset(noonUtc, TimeSpan.Zero).AddHours(-12).AddSeconds(Seconds);
    }
}
