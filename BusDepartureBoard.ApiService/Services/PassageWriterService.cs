using System.Threading.Channels;
using BusDepartureBoard.Domain;

namespace BusDepartureBoard.ApiService.Services;

/// <summary>
/// Drains the passage channel into <see cref="IPassageSink"/> so slow I/O never blocks a tick. Whatever is queued is
/// written as one batch (up to <see cref="MaxBatch"/>), which becomes one transaction in the SQLite sink.
/// </summary>
public sealed class PassageWriterService(
    Channel<StopPassage> passages,
    IPassageSink sink,
    ILogger<PassageWriterService> log) : BackgroundService
{
    private const int MaxBatch = 500;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var reader = passages.Reader;
        var batch = new List<StopPassage>(MaxBatch);

        while (await reader.WaitToReadAsync(stoppingToken))
        {
            while (batch.Count < MaxBatch && reader.TryRead(out var passage))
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
