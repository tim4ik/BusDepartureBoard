using BusDepartureBoard.Bods.Naptan;
using BusDepartureBoard.Domain;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace BusDepartureBoard.Bods.Gtfs;

/// <summary>
/// Loads the configured BODS regional GTFS zip, filtered to the scope's bounding box, into an immutable <see cref="Network"/>.
/// Checks file date and calendar end dates on load and keeps the last good zip if a download fails. If no zip can be
/// found or read, it returns an empty network so the API still starts.
/// </summary>
public sealed class BodsGtfsProvider(
    GtfsCache cache,
    IOptions<ScopeOptions> scope,
    IOptions<BlockLinkOptions> blockLinks,
    TimeZoneInfo zone,
    ILogger<BodsGtfsProvider> log,
    NaptanCache? naptan = null) : INetworkProvider
{
    /// <summary>
    /// Adds NaPTAN's indicator, street, bearing and locality to the stops, so that stops sharing a name can be told apart.
    /// The areas to ask for come from the scope stops' ATCO codes. Never fails the load: with no NaPTAN the network is as it was.
    /// </summary>
    private async Task<Network> AddStopDetailAsync(Network network, CancellationToken ct)
    {
        if (naptan is null)
        {
            return network;
        }

        var detail = await naptan.LoadAsync(NaptanStops.AreaCodes(network.ScopeStops), ct).ConfigureAwait(false);
        return NaptanStops.Apply(network, detail);
    }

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
            var network = await Task.Run(() => GtfsNetworkLoader.Load(path, serviceDate, scope.Value, zone, log, blockLinks.Value, ct), ct)
                .ConfigureAwait(false);
            return await AddStopDetailAsync(network, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is InvalidDataException or IOException or FormatException)
        {
            log.LogError(ex, "Could not read the GTFS zip at {Path}; using an empty network.", path);
            return Network.Empty(serviceDate, "unloaded");
        }
    }
}
