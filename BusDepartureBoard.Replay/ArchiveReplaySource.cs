using BusDepartureBoard.Domain;
using Microsoft.Extensions.Time.Testing;

namespace BusDepartureBoard.Replay;

/// <summary>
/// Reads archived responses in order and, before yielding each batch, advances the fake clock to its recorded fetch time
/// (1x for a demo, flat out for evaluation) so the same parser, engine and predictor run as in live mode.
/// </summary>
public sealed class ArchiveReplaySource(FakeTimeProvider clock) : IPositionSource
{
    internal FakeTimeProvider Clock => clock;

    public IAsyncEnumerable<PingBatch> ReadAsync(CancellationToken ct) =>
        throw new NotImplementedException("Build order block 7: replay source.");
}
