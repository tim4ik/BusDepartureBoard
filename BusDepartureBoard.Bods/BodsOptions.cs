namespace BusDepartureBoard.Bods;

/// <summary>Bound from <c>BusEta:Bods</c>. The API key comes from the environment (user-secrets in development).</summary>
public sealed record BodsOptions
{
    public const string Section = "BusEta:Bods";
    public string BaseUrl { get; init; } = "https://data.bus-data.dft.gov.uk/";

    /// <summary>Poll interval; the server's <c>ShortestPossibleCycle</c> wins when it is longer.</summary>
    public int PollSeconds { get; init; } = 15;

    /// <summary>
    /// After failed polls the wait doubles from the poll interval up to this. The next poll is the retry, so this bounds how
    /// long a recovered feed can go unnoticed.
    /// </summary>
    public TimeSpan MaxBackoff { get; init; } = TimeSpan.FromMinutes(2);

    /// <summary>How long one datafeed request may take before it counts as a failed poll.</summary>
    public TimeSpan RequestTimeout { get; init; } = TimeSpan.FromSeconds(30);

    /// <summary>
    /// Local hours <c>[BusyFromHour, BusyToHour)</c> in which buses are certain to run, so a poll that returns no pings at all
    /// is logged as a likely box or operator-filter mistake rather than a quiet night.
    /// </summary>
    public int BusyFromHour { get; init; } = 7;

    /// <inheritdoc cref="BusyFromHour"/>
    public int BusyToHour { get; init; } = 20;

    /// <summary>The regional GTFS zip. It is a public download: no API key is needed.</summary>
    public string GtfsUrl { get; init; } = "";

    /// <summary>Where the downloaded zip is cached (relative to the working directory).</summary>
    public string GtfsCacheDirectory { get; init; } = "data/gtfs";

    /// <summary>
    /// The cached zip's file name in <see cref="GtfsCacheDirectory"/>. Its name (without <c>.zip</c>) also starts the
    /// network version, so naming it after the region keeps versions readable.
    /// </summary>
    public string GtfsCacheFile { get; init; } = "gtfs.zip";

    /// <summary>
    /// The zip is about 230 MB, so the download gets far longer than an ordinary request. It runs at startup and on each new
    /// service day; a timeout falls back to the cached zip.
    /// </summary>
    public TimeSpan GtfsDownloadTimeout { get; init; } = TimeSpan.FromMinutes(10);

    /// <summary>
    /// NaPTAN stops for one ATCO area, as CSV; <c>{0}</c> is the area code (the first three characters of an ATCO code). A
    /// public download with no key, rate limited to 200 requests an hour. Empty turns the NaPTAN detail off.
    /// </summary>
    public string NaptanUrl { get; init; } = "https://naptan.api.dft.gov.uk/v1/access-nodes?dataFormat=csv&atcoAreaCodes={0}";

    /// <summary>Where the NaPTAN CSVs are cached (relative to the working directory).</summary>
    public string NaptanCacheDirectory { get; init; } = "data/naptan";

    /// <summary>A cached NaPTAN file younger than this is used without asking again. Stops change slowly.</summary>
    public TimeSpan NaptanMaxAge { get; init; } = TimeSpan.FromDays(7);

    /// <summary>
    /// How long loading the NaPTAN detail may hold up a timetable load, all areas together (they download in parallel). An
    /// area not done by then uses its cached file, or goes without detail.
    /// </summary>
    public TimeSpan NaptanLoadBudget { get; init; } = TimeSpan.FromSeconds(30);

    /// <summary>How long one area's NaPTAN download may take; <see cref="NaptanLoadBudget"/> usually cuts it short first.</summary>
    public TimeSpan NaptanDownloadTimeout { get; init; } = TimeSpan.FromMinutes(2);

    public string? ApiKey { get; init; }

    /// <summary>
    /// A record prints every property, and <see cref="ApiKey"/> is a secret, so this replaces the generated text with one
    /// that never shows it.
    /// </summary>
    public override string ToString() =>
        $"{nameof(BodsOptions)} {{ BaseUrl = {BaseUrl}, PollSeconds = {PollSeconds}, GtfsUrl = {GtfsUrl}, ApiKey = {(ApiKey is null ? "unset" : "***")} }}";
}
