using System.Diagnostics;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using BusDepartureBoard.Domain;
using Microsoft.Extensions.Logging;

namespace BusDepartureBoard.Bods.Gtfs;

/// <summary>
/// Builds a <see cref="Network"/> from a GTFS zip on disk. Synchronous and CPU-bound (a regional file is over a GB of
/// CSV), so callers run it off the request path. The Replay audit calls it directly. <paramref name="blockLinks"/> null
/// uses the starting thresholds.
/// </summary>
public static class GtfsNetworkLoader
{
    public static Network Load(
        string zipPath,
        DateOnly serviceDate,
        ScopeOptions scope,
        TimeZoneInfo zone,
        ILogger log,
        BlockLinkOptions? blockLinks = null,
        CancellationToken ct = default)
    {
        var clock = Stopwatch.StartNew();
        var window = new ServiceWindow(serviceDate);
        var operators = scope.OperatorFilter()?.ToHashSet(StringComparer.Ordinal);

        using var zip = ZipFile.OpenRead(zipPath);
        var feed = GtfsReader.Read(zip, window, scope.BoundingBox, operators, ct);

        var network = NetworkBuilder.Build(
            feed, window, zone, BuildVersion(zip, zipPath, feed.FileDate ?? serviceDate), blockLinks ?? new BlockLinkOptions());
        clock.Stop();

        GtfsLoadReport.Log(network, feed.Stats, clock.Elapsed, log);
        return network;
    }

    /// <summary>
    /// For example <c>yorkshire-20261123-1a2b3c4d</c>: the zip's name, its export date and a hash of its contents. The
    /// hash covers each file's name, size and CRC-32 from the zip's own directory, so it identifies the content without
    /// reading the 230 MB again.
    /// </summary>
    private static string BuildVersion(ZipArchive zip, string zipPath, DateOnly fileDate)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        foreach (var entry in zip.Entries.OrderBy(e => e.FullName, StringComparer.Ordinal))
        {
            hash.AppendData(Encoding.UTF8.GetBytes($"{entry.FullName}|{entry.Length}|{entry.Crc32:x8}\n"));
        }

        var suffix = Convert.ToHexString(hash.GetHashAndReset())[..8].ToLowerInvariant();
        return $"{Path.GetFileNameWithoutExtension(zipPath)}-{fileDate:yyyyMMdd}-{suffix}";
    }
}
