using System.Globalization;
using System.Net.Http.Headers;
using Microsoft.Extensions.Logging;

namespace BusDepartureBoard.Bods.Gtfs;

/// <summary>
/// The ETag and Last-Modified of the cached zip, stored beside it so the next download can be a conditional GET.
/// Problems reading or writing the file are never fatal: the request is simply unconditional.
/// </summary>
internal sealed class GtfsCacheValidators(string path, ILogger log)
{
    private const string ETagPrefix = "etag:";
    private const string LastModifiedPrefix = "last-modified:";

    public void AddTo(HttpRequestMessage request)
    {
        try
        {
            if (!File.Exists(path))
            {
                return;
            }

            foreach (var line in File.ReadAllLines(path))
            {
                if (line.StartsWith(ETagPrefix, StringComparison.Ordinal) &&
                    EntityTagHeaderValue.TryParse(line[ETagPrefix.Length..].Trim(), out var etag))
                {
                    request.Headers.IfNoneMatch.Add(etag);
                }
                else if (line.StartsWith(LastModifiedPrefix, StringComparison.Ordinal) &&
                    DateTimeOffset.TryParse(line[LastModifiedPrefix.Length..].Trim(), CultureInfo.InvariantCulture,
                        DateTimeStyles.AssumeUniversal, out var modified))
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

    public void Save(HttpResponseMessage response)
    {
        var lines = new List<string>();
        if (response.Headers.ETag is { } etag)
        {
            lines.Add(ETagPrefix + " " + etag);
        }

        if (response.Content.Headers.LastModified is { } modified)
        {
            lines.Add(LastModifiedPrefix + " " + modified.ToString("R", CultureInfo.InvariantCulture));
        }

        try
        {
            if (lines.Count == 0)
            {
                File.Delete(path); // stale validators would make the next request wrongly conditional
            }
            else
            {
                File.WriteAllLines(path, lines);
            }
        }
        catch (IOException ex)
        {
            log.LogDebug(ex, "Could not update the GTFS validators file.");
        }
    }
}
