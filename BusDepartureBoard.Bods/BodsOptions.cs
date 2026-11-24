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

    /// <summary>
    /// NaPTAN stops for one ATCO area, as CSV; <c>{0}</c> is the area code (the first three characters of an ATCO code). A
    /// public download with no key, rate limited to 200 requests an hour. Empty turns the NaPTAN detail off.
    /// </summary>
    public string NaptanUrl { get; set; } = "https://naptan.api.dft.gov.uk/v1/access-nodes?dataFormat=csv&atcoAreaCodes={0}";

    /// <summary>Where the NaPTAN CSVs are cached (relative to the working directory).</summary>
    public string NaptanCacheDirectory { get; set; } = "data/naptan";

    /// <summary>A cached NaPTAN file younger than this is used without asking again. Stops change slowly.</summary>
    public TimeSpan NaptanMaxAge { get; set; } = TimeSpan.FromDays(7);

    /// <summary>
    /// How long loading the NaPTAN detail may hold up a timetable load, all areas together (they download in parallel). An
    /// area not done by then uses its cached file, or goes without detail.
    /// </summary>
    public TimeSpan NaptanLoadBudget { get; set; } = TimeSpan.FromSeconds(30);

    public string? ApiKey { get; set; }
}
