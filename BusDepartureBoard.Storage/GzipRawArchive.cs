using BusDepartureBoard.Domain;
using Microsoft.Extensions.Options;

namespace BusDepartureBoard.Storage;

/// <summary>
/// Hourly gzip files of length-prefixed records (fetch time + body), kept <see cref="ArchiveOptions.RetentionDays"/> days.
/// The raw archive is the one store that cannot be rebuilt, so it is written from the first hour.
/// </summary>
public sealed class GzipRawArchive(IOptions<ArchiveOptions> options) : IRawArchive
{
    public Task AppendAsync(DateTimeOffset fetchedAt, ReadOnlyMemory<byte> body)
    {
        _ = options;
        throw new NotImplementedException("Build order block 1: skeleton, poller and raw archive.");
    }

    // TODO: a read side (IAsyncEnumerable of fetch time + body, per day) for ArchiveReplaySource.
}
