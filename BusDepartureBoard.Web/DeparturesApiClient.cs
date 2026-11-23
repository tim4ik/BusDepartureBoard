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
}

public sealed record StopInfo(string Atco, string Name, double Lat, double Lon);

/// <summary>Typed client for the read-only BusDepartureBoard.ApiService API (resolved by Aspire service discovery).</summary>
public sealed class DeparturesApiClient(HttpClient http)
{
    public async Task<Departure[]> GetDeparturesAsync(string atco, int windowMinutes = 60, CancellationToken ct = default) =>
        await http.GetFromJsonAsync<Departure[]>(
            $"/v1/stops/{Uri.EscapeDataString(atco)}/departures?window={windowMinutes}", ct) ?? [];

    public async Task<StopInfo[]> SearchStopsAsync(string query, CancellationToken ct = default) =>
        await http.GetFromJsonAsync<StopInfo[]>($"/v1/stops?q={Uri.EscapeDataString(query)}", ct) ?? [];
}
