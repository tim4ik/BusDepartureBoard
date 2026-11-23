namespace BusDepartureBoard.Bods;

/// <summary>Bound from <c>BusEta:Bods</c>. The API key comes from the environment (user-secrets in development).</summary>
public sealed class BodsOptions
{
    public const string Section = "BusEta:Bods";
    public string BaseUrl { get; set; } = "https://data.bus-data.dft.gov.uk/";

    /// <summary>Poll interval; the server's <c>ShortestPossibleCycle</c> wins when it is longer.</summary>
    public int PollSeconds { get; set; } = 15;

    public string GtfsUrl { get; set; } = "";
    public string? ApiKey { get; set; }
}
