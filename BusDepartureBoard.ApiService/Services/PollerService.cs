using System.Threading.Channels;
using BusDepartureBoard.Domain;

namespace BusDepartureBoard.ApiService.Services;

/// <summary>
/// Pumps batches from the position source (live BODS, or archive replay) into the engine's bounded channel. Archiving
/// the raw body happens inside the source, before parsing, so the archive is complete even if parsing fails.
/// </summary>
public sealed class PollerService(
    IPositionSource source,
    Channel<PingBatch> batches,
    ILogger<PollerService> log) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await foreach (var batch in source.ReadAsync(stoppingToken))
        {
            await batches.Writer.WriteAsync(batch, stoppingToken);
        }

        log.LogInformation("Position source completed; no more batches.");
    }
}
