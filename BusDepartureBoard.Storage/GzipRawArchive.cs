using System.Buffers.Binary;
using System.Globalization;
using System.IO.Compression;
using System.Runtime.CompilerServices;
using BusDepartureBoard.Domain;
using Microsoft.Extensions.Options;

namespace BusDepartureBoard.Storage;

/// <summary>
/// Hourly gzip files (<c>{Directory}/yyyy/MM/dd/HH.siri.gz</c>, hour in UTC) of records
/// <c>[int64 fetch time, unix ms][int32 length][body]</c>, kept <see cref="ArchiveOptions.RetentionDays"/> days.
/// Each append is one complete gzip member, so a file is a valid concatenation of members and a crash can lose only the
/// record being written. The raw archive is the one store that cannot be rebuilt, so it is written from the first hour.
/// </summary>
public sealed class GzipRawArchive(IOptions<ArchiveOptions> options) : IRawArchive
{
    private const int HeaderSize = sizeof(long) + sizeof(int);
    private const int MaxBodyBytes = 256 * 1024 * 1024;

    private readonly SemaphoreSlim _gate = new(1, 1);
    private DateTimeOffset _lastHour = DateTimeOffset.MinValue;

    public async Task AppendAsync(DateTimeOffset fetchedAt, ReadOnlyMemory<byte> body)
    {
        var utc = fetchedAt.ToUniversalTime();
        var hour = new DateTimeOffset(utc.Year, utc.Month, utc.Day, utc.Hour, 0, 0, TimeSpan.Zero);
        var record = Compress(utc, body.Span);

        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            var root = options.Value.Directory;
            var file = FilePath(root, hour);
            System.IO.Directory.CreateDirectory(Path.GetDirectoryName(file)!);

            // One write of one complete gzip member, opened and closed each time.
            await using (var fs = new FileStream(file, FileMode.Append, FileAccess.Write, FileShare.Read,
                bufferSize: 1, useAsync: true))
            {
                await fs.WriteAsync(record).ConfigureAwait(false);
            }

            if (hour != _lastHour)
            {
                _lastHour = hour;
                DeleteExpiredDays(root, utc, options.Value.RetentionDays);
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>
    /// Records with <paramref name="from"/> &lt;= fetch time &lt;= <paramref name="to"/>, oldest first. A truncated last
    /// record (crash mid-write) ends that hour's file quietly.
    /// </summary>
    public async IAsyncEnumerable<(DateTimeOffset FetchedAt, byte[] Body)> ReadAsync(
        DateTimeOffset from, DateTimeOffset to, [EnumeratorCancellation] CancellationToken ct = default)
    {
        var root = options.Value.Directory;
        var first = from.ToUniversalTime();
        var hour = new DateTimeOffset(first.Year, first.Month, first.Day, first.Hour, 0, 0, TimeSpan.Zero);

        for (; hour <= to; hour = hour.AddHours(1))
        {
            var file = FilePath(root, hour);
            if (!File.Exists(file))
            {
                continue;
            }

            await using var fs = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite,
                bufferSize: 4096, useAsync: true);
            await using var gz = new GZipStream(fs, CompressionMode.Decompress);

            while (await ReadRecordAsync(gz, ct).ConfigureAwait(false) is var (at, body))
            {
                if (at >= from && at <= to)
                {
                    yield return (at, body);
                }
            }
        }
    }

    private static async Task<(DateTimeOffset At, byte[] Body)?> ReadRecordAsync(Stream s, CancellationToken ct)
    {
        try
        {
            var header = new byte[HeaderSize];
            var n = await s.ReadAsync(header, ct).ConfigureAwait(false);
            if (n == 0)
            {
                return null; // clean end of file
            }

            if (n < HeaderSize)
            {
                await s.ReadExactlyAsync(header.AsMemory(n), ct).ConfigureAwait(false);
            }

            var ms = BinaryPrimitives.ReadInt64LittleEndian(header);
            var length = BinaryPrimitives.ReadInt32LittleEndian(header.AsSpan(sizeof(long)));
            if (length < 0 || length > MaxBodyBytes)
            {
                return null;
            }

            var body = new byte[length];
            await s.ReadExactlyAsync(body, ct).ConfigureAwait(false);
            return (DateTimeOffset.FromUnixTimeMilliseconds(ms), body);
        }
        catch (Exception ex) when (ex is EndOfStreamException or InvalidDataException)
        {
            return null; // truncated or damaged tail: keep what was read
        }
    }

    private static byte[] Compress(DateTimeOffset fetchedAt, ReadOnlySpan<byte> body)
    {
        var header = new byte[HeaderSize];
        BinaryPrimitives.WriteInt64LittleEndian(header, fetchedAt.ToUnixTimeMilliseconds());
        BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(sizeof(long)), body.Length);

        using var output = new MemoryStream(body.Length / 8 + 64);
        using (var gz = new GZipStream(output, CompressionLevel.Optimal, leaveOpen: true))
        {
            gz.Write(header);
            gz.Write(body);
        }

        return output.ToArray();
    }

    private static string FilePath(string root, DateTimeOffset hour) =>
        Path.Combine(root,
            hour.ToString("yyyy", CultureInfo.InvariantCulture),
            hour.ToString("MM", CultureInfo.InvariantCulture),
            hour.ToString("dd", CultureInfo.InvariantCulture),
            hour.ToString("HH", CultureInfo.InvariantCulture) + ".siri.gz");

    /// <summary>Deletes whole day folders older than the retention window. Best effort: it never fails an append.</summary>
    private static void DeleteExpiredDays(string root, DateTimeOffset now, int retentionDays)
    {
        try
        {
            if (!System.IO.Directory.Exists(root))
            {
                return;
            }

            var oldest = DateOnly.FromDateTime(now.UtcDateTime).AddDays(-retentionDays);
            foreach (var yearDir in System.IO.Directory.GetDirectories(root))
            {
                foreach (var monthDir in System.IO.Directory.GetDirectories(yearDir))
                {
                    foreach (var dayDir in System.IO.Directory.GetDirectories(monthDir))
                    {
                        if (int.TryParse(Path.GetFileName(yearDir), out var y)
                            && int.TryParse(Path.GetFileName(monthDir), out var m)
                            && int.TryParse(Path.GetFileName(dayDir), out var d)
                            && m is >= 1 and <= 12 && d >= 1 && d <= DateTime.DaysInMonth(y, m)
                            && new DateOnly(y, m, d) < oldest)
                        {
                            System.IO.Directory.Delete(dayDir, recursive: true);
                        }
                    }

                    if (!System.IO.Directory.EnumerateFileSystemEntries(monthDir).Any())
                    {
                        System.IO.Directory.Delete(monthDir);
                    }
                }

                if (!System.IO.Directory.EnumerateFileSystemEntries(yearDir).Any())
                {
                    System.IO.Directory.Delete(yearDir);
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentOutOfRangeException)
        {
            // Retention is housekeeping; try again at the next hour.
        }
    }
}
