namespace BusDepartureBoard.Domain;

/// <summary>
/// A timetable time: seconds counted from noon minus 12 hours, local time, on a service date. Trips past midnight
/// (GTFS times above 24:00) and clock changes resolve correctly because the offset is applied to the local-noon
/// instant. Conversion goes through the scope's one time zone (<see cref="ScopeOptions.TimeZone"/>) and is covered by
/// its own tests.
/// </summary>
public readonly record struct ServiceTime(DateOnly ServiceDate, int Seconds)
{
    public DateTimeOffset ToUtc(TimeZoneInfo zone)
    {
        var localNoon = ServiceDate.ToDateTime(new TimeOnly(12, 0), DateTimeKind.Unspecified);
        var noonUtc = TimeZoneInfo.ConvertTimeToUtc(localNoon, zone);
        return new DateTimeOffset(noonUtc, TimeSpan.Zero).AddHours(-12).AddSeconds(Seconds);
    }

    /// <summary>
    /// When <paramref name="date"/>'s service day starts: second 0, which is local midnight except on the two clock-change
    /// days, where it is noon minus 12 elapsed hours (an hour early in spring, an hour late in autumn).
    /// </summary>
    public static DateTimeOffset StartOfDay(DateOnly date, TimeZoneInfo zone) => new ServiceTime(date, 0).ToUtc(zone);

    /// <summary>The service day <c>[From, To)</c>: this date's start to the next date's start, as UTC instants.</summary>
    public static (DateTimeOffset From, DateTimeOffset To) ClockDay(DateOnly date, TimeZoneInfo zone) =>
        (StartOfDay(date, zone), StartOfDay(date.AddDays(1), zone));

    /// <summary>The local calendar date at an instant.</summary>
    public static DateOnly LocalDate(DateTimeOffset at, TimeZoneInfo zone) =>
        DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(at, zone).DateTime);
}
