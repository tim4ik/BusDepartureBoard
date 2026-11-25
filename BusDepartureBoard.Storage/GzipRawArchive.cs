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
/// record being written. A damaged tail is cut off once, when this process first appends to an hour's file (or after a
/// failed write); after that this instance is the file's only writer, so a full scan per append would only cost time. The
/// raw archive is the one store that cannot be rebuilt, so it is written from the first hour.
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
            var firstOfHour = hour != _lastHour;
            if (firstOfHour)
            {
                System.IO.Directory.CreateDirectory(Path.GetDirectoryName(file)!);
                RepairTail(file);
            }

            try
            {
                // One write of one complete gzip member, opened and closed each time.
                await using var fs = new FileStream(file, FileMode.Append, FileAccess.Write, FileShare.Read,
                    bufferSize: 1, useAsync: true);
                await fs.WriteAsync(record).ConfigureAwait(false);
            }
            catch
            {
                // The write may have left part of a member behind: repair before the next append.
                _lastHour = DateTimeOffset.MinValue;
                throw;
            }

            if (firstOfHour)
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

    private static void RepairTail(string file)
    {
        if (!File.Exists(file))
        {
            return;
        }

        var bytes = File.ReadAllBytes(file);
        if (bytes.Length == 0)
        {
            return;
        }

        var starts = new List<int>();
        for (var i = 0; i <= bytes.Length - 3; i++)
        {
            if (bytes[i] == 0x1f && bytes[i + 1] == 0x8b && bytes[i + 2] == 8)
            {
                starts.Add(i);
            }
        }

        if (starts.Count == 0 || starts[0] != 0)
        {
            File.Delete(file);
            return;
        }

        var validEnd = 0;
        var offset = 0;
        while (offset < bytes.Length)
        {
            var ends = starts.Where(s => s > offset)
                .Concat([bytes.Length])
                .Distinct()
                .OrderBy(s => s)
                .ToArray();
            var end = Array.Find(ends, candidate =>
                TryReadCompleteMember(bytes, offset, candidate - offset));

            if (end == 0)
            {
                if (offset == 0)
                {
                    var tailStart = Math.Max(1, bytes.Length - (8 * 1024 * 1024));
                    for (var candidate = bytes.Length - 1; candidate >= tailStart; candidate--)
                    {
                        if (TryReadCompleteMember(bytes, 0, candidate))
                        {
                            validEnd = candidate;
                            break;
                        }
                    }
                }
                break;
            }

            validEnd = end;
            offset = end;
        }

        if (validEnd == 0)
        {
            // No complete gzip member can be retained.
            File.Delete(file);
        }
        else if (validEnd < bytes.Length)
        {
            // Last complete member is before a damaged tail or trailing garbage.
            using var fs = new FileStream(file, FileMode.Open, FileAccess.Write, FileShare.Read);
            fs.SetLength(validEnd);
        }
    }

    private static bool TryReadCompleteMember(byte[] bytes, int offset, int length)
    {
        if (offset != 0 && !bytes.AsSpan(offset, Math.Min(3, length)).StartsWith((ReadOnlySpan<byte>)[0x1f, 0x8b, 8]))
        {
            return false;
        }

        try
        {
            using var compressed = new MemoryStream(bytes, offset, length, writable: false);
            using var gz = new GZipStream(compressed, CompressionMode.Decompress);
            using var output = new MemoryStream();
            gz.CopyTo(output);
            if (compressed.Position != length)
            {
                return false;
            }

            var record = output.GetBuffer().AsSpan(0, (int)output.Length);
            if (record.Length < HeaderSize)
            {
                return false;
            }

            var bodyLength = BinaryPrimitives.ReadInt32LittleEndian(record.Slice(sizeof(long)));
            return bodyLength >= 0 && bodyLength <= MaxBodyBytes
                && record.Length == HeaderSize + bodyLength;
        }
        catch (Exception ex) when (ex is EndOfStreamException or InvalidDataException or IOException)
        {
            return false;
        }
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
