using BusDepartureBoard.Domain;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace BusDepartureBoard.Bods;

/// <summary>
/// Loads the BODS regional GTFS zip (Yorkshire), filtered to the scope's bounding box, into an immutable <see cref="Network"/>.
/// Checks file date and calendar end dates on load and keeps the last good zip if a download fails.
/// </summary>
public sealed class BodsGtfsProvider(IOptions<BodsOptions> options, ILogger<BodsGtfsProvider> log) : INetworkProvider
{
    public Task<Network> LoadAsync(DateOnly serviceDate, CancellationToken ct)
    {
        _ = options;
        // TODO (block 3): download/cache the zip, stream-filter stop_times.txt, build stops, patterns, trips.
        log.LogWarning("BodsGtfsProvider is not implemented yet; using an empty network.");
        return Task.FromResult(Network.Empty(serviceDate, "unloaded"));
    }
}
