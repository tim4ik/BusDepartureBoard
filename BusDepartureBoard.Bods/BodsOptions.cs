namespace BusDepartureBoard.Bods;

/// <summary>Bound from <c>BusEta:Bods</c>. The API key comes from the environment (user-secrets in development).</summary>
public sealed class BodsOptions
{
    public const string Section = "BusEta:Bods";
    public int PollSeconds { get; set; } = 15;
    public string GtfsUrl { get; set; } = "";
    public string? ApiKey { get; set; }
}
