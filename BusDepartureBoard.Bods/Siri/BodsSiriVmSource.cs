using System.Globalization;
using System.Net;
using System.Runtime.CompilerServices;
using BusDepartureBoard.Domain;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace BusDepartureBoard.Bods.Siri;

/// <summary>
/// Polls the BODS datafeed for the configured bounding box at a fixed rate, appends each raw response to
/// <see cref="IRawArchive"/> before parsing, and yields one <see cref="PingBatch"/> per response. Errors back off
/// exponentially (capped at <see cref="MaxBackoff"/>); the next tick is the retry. The API key travels as a query
/// parameter, so request URLs are never logged and exception text is scrubbed of the key.
/// </summary>
public sealed class BodsSiriVmSource(
    HttpClient http,
    IRawArchive archive,
    TimeProvider time,
    IOptions<BodsOptions> options,
    IOptions<ScopeOptions> scope,
    FeedStatus status,
    TimeZoneInfo zone,
    ILogger<BodsSiriVmSource> log) : IPositionSource
{
    public static readonly TimeSpan MaxBackoff = TimeSpan.FromMinutes(2);
    private const int MaxResponseBytes = 64 * 1024 * 1024;
    private static readonly TimeSpan SummaryEvery = TimeSpan.FromMinutes(1);

    private OperatorPingSummary _summary = new(SummaryEvery, default);

    /// <summary>The datafeed path. The trailing slash matters: without it BODS answers 301.</summary>
    internal const string Path = "api/v1/datafeed/";

    /// <summary>
    /// <c>boundingBox</c> is <c>minLon,minLat,maxLon,maxLat</c>, formatted with the invariant culture (a comma-decimal
    /// culture would otherwise silently break it). <c>operatorRef</c> is sent only when operators are restricted.
    /// </summary>
    internal static string BuildRelativeUri(ScopeOptions scope, string apiKey)
    {
        static string N(double v) => v.ToString("0.######", CultureInfo.InvariantCulture);
        var box = scope.BoundingBox;
        var uri = $"{Path}?boundingBox={N(box.MinLon)},{N(box.MinLat)},{N(box.MaxLon)},{N(box.MaxLat)}";
        if (scope.OperatorFilter() is { } operators)
        {
            uri += "&operatorRef=" + Uri.EscapeDataString(string.Join(',', operators)).Replace("%2C", ",", StringComparison.Ordinal);
        }

        return uri + "&api_key=" + Uri.EscapeDataString(apiKey);
    }

    public async IAsyncEnumerable<PingBatch> ReadAsync([EnumeratorCancellation] CancellationToken ct)
    {
        var opts = options.Value;
        if (string.IsNullOrWhiteSpace(opts.ApiKey))
        {
            log.LogWarning("BusEta:Bods:ApiKey is not set; the BODS feed will not be polled.");
            yield break;
        }

        var configured = TimeSpan.FromSeconds(Math.Max(1, opts.PollSeconds));
        var interval = configured;
        var failures = 0;
        var nextDue = time.GetUtcNow();
        _summary = new OperatorPingSummary(SummaryEvery, nextDue);

        while (!ct.IsCancellationRequested)
        {
            var poll = await PollOnceAsync(opts.ApiKey!, ct).ConfigureAwait(false);

            TimeSpan delay;
            if (poll.Batch is not null)
            {
                failures = 0;
                // Poll at whichever is longer: our setting or the server's minimum cycle.
                interval = poll.Cycle is { } c && c > configured ? c : configured;
                nextDue += interval;
                var now = time.GetUtcNow();
                if (nextDue < now)
                {
                    nextDue = now + interval; // fell behind (slow response); skip rather than burst
                }

                delay = nextDue - now;
                yield return poll.Batch;
            }
            else
            {
                failures++;
                var backoff = TimeSpan.FromTicks(Math.Min(
                    MaxBackoff.Ticks, interval.Ticks * (1L << Math.Min(failures, 10))));
                delay = backoff;
                nextDue = time.GetUtcNow() + backoff;
            }

            try
            {
                await Task.Delay(delay, time, ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                yield break;
            }
        }
    }

    private sealed record PollResult(PingBatch? Batch, TimeSpan? Cycle);

    private sealed record Fetched(byte[] Body, DateTimeOffset FetchedAt);

    /// <summary>One request/archive/parse cycle. A null batch means the poll failed and the caller should back off.</summary>
    private async Task<PollResult> PollOnceAsync(string apiKey, CancellationToken ct)
    {
        var failed = new PollResult(null, null);

        var fetched = await FetchAsync(apiKey, ct).ConfigureAwait(false);
        if (fetched is null)
        {
            return failed;
        }

        // Archive first so a parser bug never loses data.
        await ArchiveAsync(fetched).ConfigureAwait(false);

        var delivery = TryParse(fetched, apiKey);
        if (delivery is null)
        {
            return failed;
        }

        status.RecordSuccess(fetched.FetchedAt, 200);
        Observe(delivery, fetched.Body.Length, fetched.FetchedAt);
        return new PollResult(new PingBatch(fetched.FetchedAt, delivery.Pings), delivery.ShortestPossibleCycle);
    }

    /// <summary>Requests the datafeed and reads the body. Returns null, after recording the failure, if that does not work.</summary>
    private async Task<Fetched?> FetchAsync(string apiKey, CancellationToken ct)
    {
        try
        {
            using var response = await http.GetAsync(BuildRelativeUri(scope.Value, apiKey),
                HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
            var fetchedAt = time.GetUtcNow();
            if (response.StatusCode != HttpStatusCode.OK)
            {
                // Status only: the URL carries the key.
                log.LogWarning("BODS datafeed returned HTTP {Status}.", (int)response.StatusCode);
                status.RecordFailure(fetchedAt, (int)response.StatusCode, $"HTTP {(int)response.StatusCode}");
                return null;
            }

            if (response.Content.Headers.ContentLength is > MaxResponseBytes)
            {
                throw TooLarge();
            }

            return new Fetched(await ReadBodyAsync(response.Content, ct).ConfigureAwait(false), fetchedAt);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            var message = $"{ex.GetType().Name}: {Redact(ex.Message, apiKey)}";
            log.LogWarning("BODS datafeed request failed. {Error}", message);
            status.RecordFailure(time.GetUtcNow(), null, message);
            return null;
        }
    }

    /// <summary>Reads the whole body, refusing anything over <see cref="MaxResponseBytes"/> even if no length was announced.</summary>
    private static async Task<byte[]> ReadBodyAsync(HttpContent content, CancellationToken ct)
    {
        await using var input = await content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        using var output = new MemoryStream();
        var buffer = new byte[81920];
        int read;
        while ((read = await input.ReadAsync(buffer.AsMemory(), ct).ConfigureAwait(false)) != 0)
        {
            if (output.Length + read > MaxResponseBytes)
            {
                throw TooLarge();
            }

            await output.WriteAsync(buffer.AsMemory(0, read), ct).ConfigureAwait(false);
        }

        return output.ToArray();
    }

    private static InvalidOperationException TooLarge() => new("BODS response is larger than the 64 MiB limit.");

    /// <summary>An archive failure must not stop the live feed.</summary>
    private async Task ArchiveAsync(Fetched fetched)
    {
        try
        {
            await archive.AppendAsync(fetched.FetchedAt, fetched.Body).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            log.LogError(ex, "Failed to archive a {Bytes}-byte BODS response.", fetched.Body.Length);
        }
    }

    /// <summary>Parses the response. Returns null, after recording the failure, if it is not valid SIRI-VM.</summary>
    private SiriVmDelivery? TryParse(Fetched fetched, string apiKey)
    {
        try
        {
            using var stream = new MemoryStream(fetched.Body, writable: false);
            return SiriVmParser.Parse(stream);
        }
        catch (Exception ex) when (ex is System.Xml.XmlException or InvalidOperationException or FormatException)
        {
            var message = $"{ex.GetType().Name}: {Redact(ex.Message, apiKey)}";
            log.LogError("Could not parse a {Bytes}-byte BODS response (archived). {Error}", fetched.Body.Length, message);
            status.RecordFailure(fetched.FetchedAt, 200, "parse failed: " + message);
            return null;
        }
    }

    private void Observe(SiriVmDelivery delivery, int bytes, DateTimeOffset fetchedAt)
    {
        var box = scope.Value.BoundingBox;
        var outside = delivery.Pings.Count(p => !box.Contains(p.Lat, p.Lon));
        var lag = delivery.Pings.Count == 0 ? (TimeSpan?)null : fetchedAt - delivery.Pings.Max(p => p.RecordedAt);

        log.LogInformation(
            "BODS batch: {Bytes} bytes, {Pings} pings, {Skipped} skipped, {Outside} outside box, feed lag {LagSeconds:0.#}s.",
            bytes, delivery.Pings.Count, delivery.Skipped, outside, lag?.TotalSeconds);

        if (delivery.Skipped > 0)
        {
            log.LogDebug("BODS skipped activities by reason: {Reasons}",
                string.Join(", ", delivery.SkippedByReason.Select(kv => $"{kv.Key}={kv.Value}")));
        }

        if (delivery.TimestampsWithoutOffset > 0)
        {
            log.LogDebug("{Count} BODS timestamps had no UTC offset and were treated as UTC.",
                delivery.TimestampsWithoutOffset);
        }

        // Standing version of "check the box against a known bus".
        if (outside > 0)
        {
            log.LogWarning(
                "{Outside} of {Pings} pings lie outside the configured bounding box; the box order may be wrong or the response is example data.",
                outside, delivery.Pings.Count);
        }
        else if (delivery.Pings.Count == 0 && IsBusyTime(fetchedAt))
        {
            log.LogWarning("BODS returned no pings at a busy time; check the bounding box and operator filter.");
        }

        _summary.Add(delivery.Pings);
        if (_summary.TryTake(fetchedAt, out var batches, out var operators))
        {
            log.LogInformation("BODS pings per operator over {Batches} batches: {Operators}", batches, operators);
        }
    }

    private bool IsBusyTime(DateTimeOffset at)
    {
        var hour = TimeZoneInfo.ConvertTime(at, zone).Hour;
        return hour is >= 7 and < 20;
    }

    private static string Redact(string text, string apiKey) =>
        text.Replace(apiKey, "***", StringComparison.Ordinal)
            .Replace(Uri.EscapeDataString(apiKey), "***", StringComparison.Ordinal);
}
