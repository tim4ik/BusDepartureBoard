using System.Runtime.CompilerServices;
using BusDepartureBoard.Domain;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace BusDepartureBoard.Bods;

/// <summary>
/// Polls the BODS datafeed for the configured bounding box every <see cref="BodsOptions.PollSeconds"/>, appends each raw
/// response to <see cref="IRawArchive"/> before parsing, and yields one <see cref="PingBatch"/> per response.
/// </summary>
public sealed class BodsSiriVmSource(
    HttpClient http,
    IRawArchive archive,
    TimeProvider time,
    IOptions<BodsOptions> options,
    IOptions<ScopeOptions> scope,
    ILogger<BodsSiriVmSource> log) : IPositionSource
{
    public async IAsyncEnumerable<PingBatch> ReadAsync([EnumeratorCancellation] CancellationToken ct)
    {
        _ = (http, archive, time, scope);
        if (string.IsNullOrWhiteSpace(options.Value.ApiKey))
        {
            log.LogWarning("BusEta:Bods:ApiKey is not set; the BODS feed will not be polled.");
            yield break;
        }

        // TODO (block 1): GET /api/v1/datafeed?boundingBox=...&api_key=... (verify bbox coordinate order against a known bus),
        // archive.AppendAsync(fetchedAt, body), SiriVmParser.Parse, yield new PingBatch(fetchedAt, pings), delay PollSeconds.
        log.LogWarning("BodsSiriVmSource polling is not implemented yet.");
        await Task.CompletedTask;
        yield break;
    }
}
