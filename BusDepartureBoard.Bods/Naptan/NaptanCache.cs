using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace BusDepartureBoard.Bods.Naptan;

/// <summary>
/// Keeps one NaPTAN CSV per ATCO area on disk and reads them. A file younger than <see cref="BodsOptions.NaptanMaxAge"/> is
/// used as it is. Otherwise the download streams to a <c>.tmp</c> file that replaces the cached one only once it parses as
/// NaPTAN, so a failed or partial download never destroys the last good file. Everything here is best effort: stop detail is
/// a nicety, so any failure is logged and the stops simply go without it.
/// </summary>
public sealed class NaptanCache(HttpClient http, IOptions<BodsOptions> options, TimeProvider time, ILogger<NaptanCache> log)
{
    private string CacheDirectory => options.Value.NaptanCacheDirectory;

    public string PathFor(string area) => Path.Combine(CacheDirectory, area + "Stops.csv");

    /// <summary>The detail for every stop in the given areas that NaPTAN knows, from cache or download.</summary>
    public async Task<Dictionary<string, NaptanStop>> LoadAsync(IEnumerable<string> areas, CancellationToken ct)
    {
        var all = new Dictionary<string, NaptanStop>(StringComparer.Ordinal);
        var url = options.Value.NaptanUrl;
        if (string.IsNullOrWhiteSpace(url))
        {
            return all;
        }

        // Stop detail is a nicety: it must not hold the timetable (and so every board) back for long. The areas download
        // together, and whatever is not done within the budget falls back to its cached file.
        using var budget = CancellationTokenSource.CreateLinkedTokenSource(ct);
        budget.CancelAfter(options.Value.NaptanLoadBudget);
        var loads = areas.Distinct(StringComparer.Ordinal)
            .Select(area => LoadAreaAsync(url, area, budget.Token, ct))
            .ToList();
        foreach (var stops in await Task.WhenAll(loads).ConfigureAwait(false))
        {
            foreach (var (atco, stop) in stops)
            {
                all[atco] = stop;
            }
        }

        log.LogInformation("NaPTAN detail for {Stops} stops", all.Count);
        return all;
    }

    /// <summary>
    /// One area's stops, or none. <paramref name="budget"/> bounds the download; only <paramref name="ct"/> (shutdown) is
    /// allowed to escape as a cancellation.
    /// </summary>
    private async Task<IReadOnlyList<(string Atco, NaptanStop Stop)>> LoadAreaAsync(
        string url, string area, CancellationToken budget, CancellationToken ct)
    {
        try
        {
            var path = await EnsureAsync(url, area, budget, ct).ConfigureAwait(false);
            if (path is null)
            {
                return [];
            }

            await using var stream = File.OpenRead(path);
            return NaptanStops.Read(stream).Select(kv => (kv.Key, kv.Value)).ToList();
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            log.LogWarning("NaPTAN area {Area} could not be loaded ({Error}); its stops go without detail.",
                area, $"{ex.GetType().Name}: {ex.Message}");
            return [];
        }
    }

    /// <summary>The path of a usable file for the area, or null when there is none.</summary>
    private async Task<string?> EnsureAsync(string urlTemplate, string area, CancellationToken budget, CancellationToken ct)
    {
        var path = PathFor(area);
        var existing = File.Exists(path) ? path : null;
        if (existing is not null && time.GetUtcNow() - File.GetLastWriteTimeUtc(path) < options.Value.NaptanMaxAge)
        {
            return existing;
        }

        var temp = path + ".tmp";
        try
        {
            Directory.CreateDirectory(CacheDirectory);
            using (var response = await http.GetAsync(
                       string.Format(System.Globalization.CultureInfo.InvariantCulture, urlTemplate, area),
                       HttpCompletionOption.ResponseHeadersRead, budget).ConfigureAwait(false))
            {
                response.EnsureSuccessStatusCode();
                await using var file = File.Create(temp);
                await response.Content.CopyToAsync(file, budget).ConfigureAwait(false);
            }

            await using (var check = File.OpenRead(temp))
            {
                NaptanStops.Read(check); // throws on anything that is not a NaPTAN stops file
            }

            File.Move(temp, path, overwrite: true);
            return path;
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            log.LogWarning("NaPTAN download for area {Area} failed ({Error}); {Fallback}.", area,
                $"{ex.GetType().Name}: {ex.Message}", existing is null ? "no cached file" : "using the cached file");
            try
            {
                File.Delete(temp);
            }
            catch (IOException)
            {
            }

            return existing;
        }
    }
}
