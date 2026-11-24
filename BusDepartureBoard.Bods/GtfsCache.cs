using System.Diagnostics;
using System.IO.Compression;
using System.Net;
using System.Net.Http.Headers;
using BusDepartureBoard.Domain;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace BusDepartureBoard.Bods;

/// <summary>
/// Keeps the BODS regional GTFS zip on disk. The download streams to a <c>.tmp</c> file that replaces the cached zip
/// only after it checks out as a zip, so a failed or partial download never destroys the last good one. When the server
/// sends an ETag or Last-Modified they are stored beside the zip and sent back as a conditional GET.
/// </summary>
public sealed class GtfsCache(
    HttpClient http,
    IOptions<BodsOptions> options,
    ILogger<GtfsCache> log)
{
    public const string FileName = "yorkshire.zip";

    private string Directory => options.Value.GtfsCacheDirectory;
    public string ZipPath => Path.Combine(Directory, FileName);
    private string ValidatorsPath => ZipPath + ".validators";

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
            if (existing is null)
            {
                log.LogWarning("BusEta:Bods:GtfsUrl is not set and there is no cached GTFS zip at {Path}.", ZipPath);
            }
            else
            {
                log.LogInformation("BusEta:Bods:GtfsUrl is not set; using the cached GTFS zip.");
            }

            return existing;
        }

        var tmp = ZipPath + ".tmp";
        try
        {
            System.IO.Directory.CreateDirectory(Directory);
            using var request = new HttpRequestMessage(HttpMethod.Get, url);
            if (existing is not null)
            {
                AddConditionalHeaders(request);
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
                    existing is null ? "there is no cached zip" : "keeping the cached zip");
                return existing;
            }

            long bytes;
            await using (var input = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false))
            await using (var output = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 16, useAsync: true))
            {
                await input.CopyToAsync(output, 1 << 16, ct).ConfigureAwait(false);
                bytes = output.Length;
            }

            VerifyZip(tmp);
            File.Move(tmp, ZipPath, overwrite: true);
            WriteValidators(response);
            log.LogInformation("Downloaded the GTFS zip: {Megabytes:0.0} MB in {Seconds:0.0}s.",
                bytes / (1024.0 * 1024.0), clock.Elapsed.TotalSeconds);
            return ZipPath;
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            log.LogWarning("GTFS download failed ({Error}); {Fallback}.", $"{ex.GetType().Name}: {ex.Message}",
                existing is null ? "there is no cached zip" : "keeping the cached zip");
            TryDelete(tmp);
            return existing;
        }
    }

    private void AddConditionalHeaders(HttpRequestMessage request)
    {
        try
        {
            if (!File.Exists(ValidatorsPath))
            {
                return;
            }

            foreach (var line in File.ReadAllLines(ValidatorsPath))
            {
                if (line.StartsWith("etag:", StringComparison.Ordinal) &&
                    EntityTagHeaderValue.TryParse(line[5..].Trim(), out var etag))
                {
                    request.Headers.IfNoneMatch.Add(etag);
                }
                else if (line.StartsWith("last-modified:", StringComparison.Ordinal) &&
                    DateTimeOffset.TryParse(line[14..].Trim(), System.Globalization.CultureInfo.InvariantCulture,
                        System.Globalization.DateTimeStyles.AssumeUniversal, out var modified))
                {
                    request.Headers.IfModifiedSince = modified;
                }
            }
        }
        catch (IOException)
        {
            // No validators: the request is simply unconditional.
        }
    }

    private void WriteValidators(HttpResponseMessage response)
    {
        var lines = new List<string>();
        if (response.Headers.ETag is { } etag)
        {
            lines.Add("etag: " + etag);
        }

        if (response.Content.Headers.LastModified is { } modified)
        {
            lines.Add("last-modified: " + modified.ToString("R", System.Globalization.CultureInfo.InvariantCulture));
        }

        try
        {
            if (lines.Count == 0)
            {
                File.Delete(ValidatorsPath); // stale validators would make the next request wrongly conditional
            }
            else
            {
                File.WriteAllLines(ValidatorsPath, lines);
            }
        }
        catch (IOException ex)
        {
            log.LogDebug(ex, "Could not update the GTFS validators file.");
        }
    }

    /// <summary>A half-written file or an HTML error page is not a zip with the files we need.</summary>
    private static void VerifyZip(string path)
    {
        using var zip = ZipFile.OpenRead(path);
        foreach (var required in new[] { "stops.txt", "trips.txt", "stop_times.txt" })
        {
            if (zip.GetEntry(required) is null)
            {
                throw new InvalidDataException($"The downloaded file has no {required}.");
            }
        }
    }

    private static void TryDelete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }
}
