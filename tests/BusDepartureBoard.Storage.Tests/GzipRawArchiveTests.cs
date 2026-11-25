using System.IO.Compression;
using System.Text;
using Microsoft.Extensions.Options;

namespace BusDepartureBoard.Storage.Tests;

public sealed class GzipRawArchiveTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "busdepartureboard-archive-" + Guid.NewGuid().ToString("N"));
    private readonly GzipRawArchive _archive;

    public GzipRawArchiveTests() =>
        _archive = new GzipRawArchive(Options.Create(new ArchiveOptions { Directory = _dir, RetentionDays = 30 }));

    public void Dispose()
    {
        if (Directory.Exists(_dir))
        {
            Directory.Delete(_dir, recursive: true);
        }
    }

    private static DateTimeOffset T(int day, int hour, int minute = 0, int second = 0) =>
        new(2026, 11, day, hour, minute, second, TimeSpan.Zero);

    private static byte[] B(string s) => Encoding.UTF8.GetBytes(s);

    private async Task<List<(DateTimeOffset At, string Body)>> ReadAll(DateTimeOffset from, DateTimeOffset to)
    {
        var list = new List<(DateTimeOffset, string)>();
        await foreach (var (at, body) in _archive.ReadAsync(from, to))
        {
            list.Add((at, Encoding.UTF8.GetString(body)));
        }

        return list;
    }

    private string HourFile(int day, int hour) => Path.Combine(_dir, "2026", "11", day.ToString("00"), hour.ToString("00") + ".siri.gz");

    [Fact]
    public async Task Round_trip_returns_the_exact_bytes_and_fetch_time_to_the_millisecond()
    {
        var body = Enumerable.Range(0, 5000).Select(i => (byte)(i % 251)).ToArray(); // binary, not just text
        var at = T(23, 10, 15, 30).AddMilliseconds(123);

        await _archive.AppendAsync(at, body);

        var records = new List<(DateTimeOffset At, byte[] Body)>();
        await foreach (var r in _archive.ReadAsync(T(23, 0), T(24, 0)))
        {
            records.Add(r);
        }

        var single = Assert.Single(records);
        Assert.Equal(at, single.At);
        Assert.Equal(body, single.Body);
        Assert.True(File.Exists(HourFile(23, 10)));
    }

    [Fact]
    public async Task Several_records_share_one_hourly_file_in_order()
    {
        await _archive.AppendAsync(T(23, 10, 0, 1), B("one"));
        await _archive.AppendAsync(T(23, 10, 0, 16), B("two"));
        await _archive.AppendAsync(T(23, 10, 59, 59), B(""));

        var all = await ReadAll(T(23, 0), T(24, 0));

        Assert.Equal(["one", "two", ""], all.Select(r => r.Body));
        Assert.Single(Directory.GetFiles(Path.GetDirectoryName(HourFile(23, 10))!));
    }

    [Fact]
    public async Task The_file_is_a_plain_concatenation_of_gzip_members_that_GZipStream_reads_through()
    {
        await _archive.AppendAsync(T(23, 10), B("aaaa"));
        await _archive.AppendAsync(T(23, 10, 0, 15), B("bbbb"));

        await using var fs = File.OpenRead(HourFile(23, 10));
        await using var gz = new GZipStream(fs, CompressionMode.Decompress);
        using var ms = new MemoryStream();
        await gz.CopyToAsync(ms);

        Assert.Equal(2 * (8 + 4 + 4), ms.Length); // two records of header + 4-byte body
    }

    [Fact]
    public async Task A_truncated_last_record_is_ignored_and_earlier_records_survive()
    {
        await _archive.AppendAsync(T(23, 10, 0, 1), B("complete"));
        await _archive.AppendAsync(T(23, 10, 0, 16), B(string.Concat(Enumerable.Repeat("lost-in-crash ", 500))));
        var file = HourFile(23, 10);
        var bytes = await File.ReadAllBytesAsync(file);
        await File.WriteAllBytesAsync(file, bytes[..^20]); // chop the tail of the second gzip member

        var all = await ReadAll(T(23, 0), T(24, 0));

        Assert.Equal(["complete"], all.Select(r => r.Body));
    }

    [Fact]
    public async Task Append_after_a_crash_still_produces_a_readable_file_for_complete_records()
    {
        await _archive.AppendAsync(T(23, 10, 0, 1), B("first"));
        var file = HourFile(23, 10);
        var bytes = await File.ReadAllBytesAsync(file);
        await File.AppendAllTextAsync(file, "garbage"); // not a gzip member

        // The crash ended the process: the restarted service is a new archive, which repairs the file on its first append.
        var restarted = new GzipRawArchive(Options.Create(new ArchiveOptions { Directory = _dir, RetentionDays = 30 }));
        await restarted.AppendAsync(T(23, 10, 0, 30), B("second"));
        var all = await ReadAll(T(23, 0), T(24, 0));

        Assert.Equal(["first", "second"], all.Select(r => r.Body));
        Assert.True(bytes.Length > 0);
    }

    [Fact]
    public async Task Hour_rolls_over_to_a_new_file_using_utc()
    {
        var plusOne = new DateTimeOffset(2026, 11, 23, 11, 59, 59, TimeSpan.FromHours(1)); // 10:59:59 UTC
        await _archive.AppendAsync(plusOne, B("a"));
        await _archive.AppendAsync(T(23, 11, 0, 0), B("b"));

        Assert.True(File.Exists(HourFile(23, 10)));
        Assert.True(File.Exists(HourFile(23, 11)));
        Assert.Equal(["a", "b"], (await ReadAll(T(23, 0), T(24, 0))).Select(r => r.Body));
    }

    [Fact]
    public async Task Read_filters_by_fetch_time_range_across_hours_and_days()
    {
        await _archive.AppendAsync(T(22, 23, 59, 50), B("d1"));
        await _archive.AppendAsync(T(23, 0, 0, 5), B("d2"));
        await _archive.AppendAsync(T(23, 5, 30), B("d3"));
        await _archive.AppendAsync(T(23, 12, 0, 0), B("d4"));

        Assert.Equal(["d2", "d3"], (await ReadAll(T(23, 0, 0, 1), T(23, 6))).Select(r => r.Body));
        Assert.Equal(["d1", "d2", "d3", "d4"], (await ReadAll(T(22, 0), T(24, 0))).Select(r => r.Body));
        Assert.Empty(await ReadAll(T(25, 0), T(26, 0)));
    }

    [Fact]
    public async Task Retention_deletes_day_folders_older_than_the_window_when_the_hour_rolls_over()
    {
        var opts = new ArchiveOptions { Directory = _dir, RetentionDays = 3 };
        var archive = new GzipRawArchive(Options.Create(opts));
        await archive.AppendAsync(new DateTimeOffset(2026, 10, 30, 12, 0, 0, TimeSpan.Zero), B("old"));  // 24 days old
        await archive.AppendAsync(new DateTimeOffset(2026, 11, 20, 12, 0, 0, TimeSpan.Zero), B("edge")); // exactly 3 days: kept
        Assert.True(Directory.Exists(Path.Combine(_dir, "2026", "11", "20")));

        await archive.AppendAsync(new DateTimeOffset(2026, 11, 23, 12, 0, 0, TimeSpan.Zero), B("now")); // new hour -> sweep

        Assert.False(Directory.Exists(Path.Combine(_dir, "2026", "10")));
        Assert.True(Directory.Exists(Path.Combine(_dir, "2026", "11", "20")));
        Assert.True(Directory.Exists(Path.Combine(_dir, "2026", "11", "23")));
    }

    [Fact]
    public async Task Concurrent_appends_do_not_corrupt_the_file()
    {
        await Task.WhenAll(Enumerable.Range(0, 20).Select(i => _archive.AppendAsync(T(23, 10, 0, i), B("r" + i))));

        var all = await ReadAll(T(23, 0), T(24, 0));

        Assert.Equal(20, all.Count);
        Assert.Equal(20, all.Select(r => r.Body).Distinct().Count());
    }
}
