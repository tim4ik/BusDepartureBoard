using System.IO.Compression;

namespace BusDepartureBoard.Bods.Gtfs.Readers;

/// <summary>When the export was produced: from feed_info.txt, else the newest file in the zip.</summary>
internal static class FeedInfoReader
{
    public static DateOnly? ReadFileDate(ZipArchive zip) => FromFeedInfo(zip) ?? FromEntries(zip);

    private static DateOnly? FromFeedInfo(ZipArchive zip)
    {
        using var table = GtfsTable.Open(zip, "feed_info.txt");
        if (table is null || !table.Read())
        {
            return null;
        }

        // BODS writes feed_version as YYYYMMDD_HHMMSS: the date the export was produced.
        var version = table.Text(table.Column("feed_version")).Trim();
        return version.Length >= 8 && GtfsFormat.TryParseDate(version.AsSpan(0, 8), out var date) ? date : null;
    }

    private static DateOnly? FromEntries(ZipArchive zip) =>
        zip.Entries.Count == 0
            ? null
            : DateOnly.FromDateTime(zip.Entries.Max(e => e.LastWriteTime.DateTime));
}
