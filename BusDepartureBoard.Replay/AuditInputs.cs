using BusDepartureBoard.Bods.Gtfs;
using BusDepartureBoard.Bods.Siri;
using BusDepartureBoard.Domain;
using BusDepartureBoard.Engine.Prediction;
using BusDepartureBoard.Engine.Tracking;
using BusDepartureBoard.Storage;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace BusDepartureBoard.Replay;

/// <summary>What every audit reads: the network for a date, the archived responses of that date, and an engine built as the API builds it.</summary>
internal static class AuditInputs
{
    public static Network LoadNetwork(string zipPath, DateOnly date, ScopeConfig config) =>
        GtfsNetworkLoader.Load(zipPath, date, config.Scope, config.Zone, NullLogger.Instance, config.BlockLinks);

    public static GzipRawArchive OpenArchive(string directory) =>
        new(Options.Create(new ArchiveOptions { Directory = directory }));

    /// <summary>The archived responses of <paramref name="date"/>'s clock day, in order.</summary>
    public static IAsyncEnumerable<(DateTimeOffset FetchedAt, byte[] Body)> ReadDay(string archiveDir, DateOnly date, TimeZoneInfo zone)
    {
        var (from, to) = ServiceTime.ClockDay(date, zone);
        return OpenArchive(archiveDir).ReadAsync(from, to);
    }

    /// <summary>Parses each response with the live parser. A response that is not valid SIRI-VM becomes null and is counted by the caller.</summary>
    public static async Task<List<PingBatch?>> ParseAsync(IAsyncEnumerable<(DateTimeOffset FetchedAt, byte[] Body)> responses)
    {
        var batches = new List<PingBatch?>();
        await foreach (var (fetchedAt, body) in responses.ConfigureAwait(false))
        {
            try
            {
                using var stream = new MemoryStream(body, writable: false);
                batches.Add(new PingBatch(fetchedAt, SiriVmParser.Parse(stream).Pings));
            }
            catch (System.Xml.XmlException)
            {
                batches.Add(null);
            }
        }

        return batches;
    }

    /// <summary>The engine with the live matcher and predictor, on the given zone and thresholds.</summary>
    public static Engine.Engine CreateEngine(
        Network network, TimeZoneInfo zone, TrackingOptions tracking, PredictionOptions prediction) =>
        new(network, new LineOriginTimeMatcher(tracking), new ScheduleDelayPredictor(zone, prediction), zone, tracking, prediction);
}
