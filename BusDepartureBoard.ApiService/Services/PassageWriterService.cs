using System.Threading.Channels;
using BusDepartureBoard.Domain;
using Microsoft.Extensions.Options;

namespace BusDepartureBoard.ApiService.Services;

/// <summary>
/// Drains the passage channel into <see cref="IPassageSink"/> so slow I/O never blocks a tick. Whatever is queued is
/// written as one batch (up to <see cref="PipelineOptions.PassageWriteBatch"/>), which becomes one transaction in the
/// SQLite sink.
/// </summary>
public sealed class PassageWriterService(
    Channel<StopPassage> passages,
    IPassageSink sink,
    IOptions<PipelineOptions> options,
    ILogger<PassageWriterService> log) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var maxBatch = options.Value.PassageWriteBatch;
        var reader = passages.Reader;
        var batch = new List<StopPassage>(maxBatch);

        while (await reader.WaitToReadAsync(stoppingToken))
        {
            while (batch.Count < maxBatch && reader.TryRead(out var passage))
            {
                batch.Add(passage);
            }

            try
            {
                sink.Write(batch);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // A storage failure must not stop the engine or the API; the raw archive can rebuild lost passages.
                log.LogError(ex, "Failed to write {Count} stop passages; they were dropped.", batch.Count);
            }

            batch.Clear();
        }
    }
}
