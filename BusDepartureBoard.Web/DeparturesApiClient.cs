namespace BusDepartureBoard.Web;

public sealed record OperatorInfo(string Noc, string Name);

public sealed record Departure(
    string TripId,
    OperatorInfo Operator,
    string Line,
    string? Destination,
    DateTimeOffset Scheduled,
    DateTimeOffset Expected,
    string Source,
    int? LastSeenSeconds,
    double? UncertaintySeconds)
{
    public bool IsLive => Source == "live";

    /// <summary>A bus waiting at the terminus is expected to run the trip (the time is its earliest departure).</summary>
    public bool IsInferred => Source == "inferred";

    /// <summary>A bus this close shows a countdown in minutes; further out it shows its clock time.</summary>
    public const int CountdownMinutes = 20;

    /// <summary>The time to show: minutes while the bus is under <see cref="CountdownMinutes"/> away, the clock time after.</summary>
    public string DueText(DateTimeOffset now, TimeZoneInfo zone)
    {
        var minutes = (int)Math.Ceiling((Expected - now).TotalMinutes);
        return minutes switch
        {
            <= 0 => "Due",
            < CountdownMinutes => $"{minutes} min",
            _ => Clock(Expected, zone),
        };
    }

    /// <summary>The timetable time, when the expected time differs from it by a minute or more.</summary>
    public string? ScheduledNote(TimeZoneInfo zone) =>
        Math.Abs((Expected - Scheduled).TotalSeconds) >= 60 ? $"sched. {Clock(Scheduled, zone)}" : null;

    private static string Clock(DateTimeOffset at, TimeZoneInfo zone) =>
        TimeZoneInfo.ConvertTime(at, zone).ToString("HH:mm", System.Globalization.CultureInfo.InvariantCulture);

    public string SourceLabel => IsLive ? "live" : IsInferred ? "bus arriving" : "scheduled";
}

public sealed record StopInfo(
    string Atco, string Name, double Lat, double Lon,
    string? Indicator = null, string? Street = null, string? Bearing = null, string? Locality = null)
{
    /// <summary>What tells this stop from others of the same name: "Stop RE, Station Road, heading N, York".</summary>
    public string? Detail
    {
        get
        {
            var parts = new[] { Indicator, Street, Bearing is null ? null : "heading " + Bearing, Locality }
                .Where(p => !string.IsNullOrWhiteSpace(p));
            var text = string.Join(", ", parts);
            return text.Length == 0 ? null : text;
        }
    }
}

/// <summary>Typed client for the read-only BusDepartureBoard.ApiService API (resolved by Aspire service discovery).</summary>
public sealed class DeparturesApiClient(HttpClient http)
{
    public async Task<Departure[]> GetDeparturesAsync(string atco, int windowMinutes = 60, CancellationToken ct = default) =>
        await http.GetFromJsonAsync<Departure[]>(
            $"/v1/stops/{Uri.EscapeDataString(atco)}/departures?window={windowMinutes}", ct) ?? [];

    public async Task<StopInfo[]> SearchStopsAsync(string query, CancellationToken ct = default) =>
        await http.GetFromJsonAsync<StopInfo[]>($"/v1/stops?q={Uri.EscapeDataString(query)}", ct) ?? [];
}
