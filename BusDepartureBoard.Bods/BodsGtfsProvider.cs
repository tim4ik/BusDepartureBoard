using BusDepartureBoard.Bods.Gtfs;
using BusDepartureBoard.Domain;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace BusDepartureBoard.Bods;

/// <summary>
/// Loads the BODS regional GTFS zip (Yorkshire), filtered to the scope's bounding box, into an immutable <see cref="Network"/>.
/// Checks file date and calendar end dates on load and keeps the last good zip if a download fails. If no zip can be
/// found or read, it returns an empty network so the API still starts.
/// </summary>
public sealed class BodsGtfsProvider(
    GtfsCache cache,
    IOptions<ScopeOptions> scope,
    TimeZoneInfo zone,
    ILogger<BodsGtfsProvider> log) : INetworkProvider
{
    public async Task<Network> LoadAsync(DateOnly serviceDate, CancellationToken ct)
    {
        var path = await cache.EnsureAsync(ct).ConfigureAwait(false);
        if (path is null)
        {
            log.LogWarning("No GTFS zip is available; using an empty network.");
            return Network.Empty(serviceDate, "unloaded");
        }

        try
        {
            // The parse is CPU-bound and takes seconds: keep it off the caller's thread.
            return await Task.Run(() => GtfsNetworkLoader.Load(path, serviceDate, scope.Value, zone, log, ct), ct)
                .ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is InvalidDataException or IOException or FormatException)
        {
            log.LogError(ex, "Could not read the GTFS zip at {Path}; using an empty network.", path);
            return Network.Empty(serviceDate, "unloaded");
        }
    }
}
