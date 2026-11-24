namespace BusDepartureBoard.Bods.Gtfs;

/// <summary>
/// The service dates a <see cref="Domain.Network"/> loads: the day before, the day itself and the day after. The day
/// before matters only for trips that run past midnight; the day after only for early runs before the restart.
/// </summary>
internal readonly record struct ServiceWindow(DateOnly Current)
{
    /// <summary>A trip from the previous service date matters only if it runs past this many seconds (24:00).</summary>
    internal const int PreviousDayTailSeconds = 24 * 3600;

    /// <summary>A trip from the next service date matters only if it starts before this (06:00): early runs.</summary>
    internal const int NextDayEarlyRunSeconds = 6 * 3600;

    public DateOnly Previous => Current.AddDays(-1);
    public DateOnly Next => Current.AddDays(1);
    public DateOnly[] Dates => [Previous, Current, Next];

    /// <summary>
    /// Whether a trip that is active on <paramref name="date"/> is worth loading for it, given its first departure and
    /// its last arrival in service-day seconds.
    /// </summary>
    public bool Wants(DateOnly date, int firstDepartureSeconds, int lastArrivalSeconds)
    {
        if (date < Current)
        {
            return lastArrivalSeconds >= PreviousDayTailSeconds;
        }

        if (date > Current)
        {
            return firstDepartureSeconds < NextDayEarlyRunSeconds;
        }

        return true;
    }
}
