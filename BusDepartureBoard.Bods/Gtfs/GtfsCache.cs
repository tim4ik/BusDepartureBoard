using System.Diagnostics;
using System.IO.Compression;
using System.Net;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace BusDepartureBoard.Bods.Gtfs;

/// <summary>
/// Keeps the BODS regional GTFS zip on disk (<see cref="BodsOptions.GtfsCacheFile"/>). A download replaces the cached zip
/// only after it checks out as a zip (see <see cref="CachedDownload"/>), so a failed or partial download never destroys the
/// last good one. When the server sends an ETag or Last-Modified they are stored beside the zip and sent back as a
/// conditional GET.
/// </summary>
public sealed class GtfsCache(
    HttpClient http,
    IOptions<BodsOptions> options,
    ILogger<GtfsCache> log)
{
    private static readonly string[] RequiredEntries = ["stops.txt", "trips.txt", "stop_times.txt"];

    private readonly GtfsCacheValidators _validators =
        new(Path.Combine(options.Value.GtfsCacheDirectory, options.Value.GtfsCacheFile + ".validators"), log);

    public string ZipPath => Path.Combine(options.Value.GtfsCacheDirectory, options.Value.GtfsCacheFile);

    /// <summary>
    /// Brings the cached zip up to date and returns its path, or null when there is no zip at all (not configured, or
    /// the first download failed). Download problems are logged and fall back to the existing zip; only cancellation throws.
    /// </summary>
    public async Task<string?> EnsureAsync(CancellationToken ct)
    {
        var existing = File.Exists(ZipPath) ? ZipPath : null;
        var url = options.Value.GtfsUrl;
        if (string.IsNullOrWhiteSpace(url))
        {
            LogNotConfigured(existing);
            return existing;
        }

        try
        {
            return await DownloadAsync(url, existing, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            log.LogWarning("GTFS download failed ({Error}); {Fallback}.", FeedText.Describe(ex), Fallback(existing));
            return existing;
        }
    }

    /// <summary>Returns the path to use: the fresh zip, or <paramref name="existing"/> when the server has nothing newer.</summary>
    private async Task<string?> DownloadAsync(string url, string? existing, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        if (existing is not null)
        {
            _validators.AddTo(request);
        }

        var clock = Stopwatch.StartNew();
        using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct)
            .ConfigureAwait(false);

        if (response.StatusCode == HttpStatusCode.NotModified && existing is not null)
        {
            log.LogInformation("GTFS zip is unchanged on the server (HTTP 304); using the cached copy.");
            return existing;
        }

        if (response.StatusCode != HttpStatusCode.OK)
        {
            log.LogWarning("GTFS download returned HTTP {Status}; {Fallback}.", (int)response.StatusCode,
                Fallback(existing));
            return existing;
        }

        var bytes = await CachedDownload.ReplaceAsync(response, ZipPath, VerifyZip, ct).ConfigureAwait(false);
        _validators.Save(response);
        log.LogInformation("Downloaded the GTFS zip: {Megabytes:0.0} MB in {Seconds:0.0}s.",
            bytes / (1024.0 * 1024.0), clock.Elapsed.TotalSeconds);
        return ZipPath;
    }

    private void LogNotConfigured(string? existing)
    {
        if (existing is null)
        {
            log.LogWarning("BusEta:Bods:GtfsUrl is not set and there is no cached GTFS zip at {Path}.", ZipPath);
        }
        else
        {
            log.LogInformation("BusEta:Bods:GtfsUrl is not set; using the cached GTFS zip.");
        }
    }

    private static string Fallback(string? existing) =>
        existing is null ? "there is no cached zip" : "keeping the cached zip";

    /// <summary>A half-written file or an HTML error page is not a zip with the files we need.</summary>
    private static void VerifyZip(string path)
    {
        using var zip = ZipFile.OpenRead(path);
        foreach (var required in RequiredEntries)
        {
            if (zip.GetEntry(required) is null)
            {
                throw new InvalidDataException($"The downloaded file has no {required}.");
            }
        }
    }
}
