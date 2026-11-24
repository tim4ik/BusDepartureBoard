namespace BusDepartureBoard.Bods;

/// <summary>Bound from <c>BusEta:Bods</c>. The API key comes from the environment (user-secrets in development).</summary>
public sealed class BodsOptions
{
    public const string Section = "BusEta:Bods";
    public string BaseUrl { get; set; } = "https://data.bus-data.dft.gov.uk/";

    /// <summary>Poll interval; the server's <c>ShortestPossibleCycle</c> wins when it is longer.</summary>
    public int PollSeconds { get; set; } = 15;

    /// <summary>The regional GTFS zip. It is a public download: no API key is needed.</summary>
    public string GtfsUrl { get; set; } = "";

    /// <summary>Where the downloaded zip is cached (relative to the working directory).</summary>
    public string GtfsCacheDirectory { get; set; } = "data/gtfs";

    public string? ApiKey { get; set; }
}
