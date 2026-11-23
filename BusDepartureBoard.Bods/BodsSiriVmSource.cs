using System.Globalization;
using System.Net;
using System.Runtime.CompilerServices;
using BusDepartureBoard.Domain;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace BusDepartureBoard.Bods;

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

    private readonly Dictionary<string, int> _operatorPings = [];
    private DateTimeOffset _lastSummary;
    private int _batchesSinceSummary;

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
        var ops = scope.Operators?.Trim();
        if (!string.IsNullOrEmpty(ops) && ops != "*")
        {
            uri += "&operatorRef=" + Uri.EscapeDataString(ops).Replace("%2C", ",", StringComparison.Ordinal);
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
        _lastSummary = nextDue;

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

    /// <summary>One request/archive/parse cycle. A null batch means the poll failed and the caller should back off.</summary>
    private async Task<PollResult> PollOnceAsync(string apiKey, CancellationToken ct)
    {
        var failed = new PollResult(null, null);
        byte[] body;
        DateTimeOffset fetchedAt;
        try
        {
            using var response = await http.GetAsync(BuildRelativeUri(scope.Value, apiKey),
                HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
            fetchedAt = time.GetUtcNow();
            if (response.StatusCode != HttpStatusCode.OK)
            {
                // Status only: the URL carries the key.
                log.LogWarning("BODS datafeed returned HTTP {Status}.", (int)response.StatusCode);
                status.RecordFailure(fetchedAt, (int)response.StatusCode, $"HTTP {(int)response.StatusCode}");
                return failed;
            }

            if (response.Content.Headers.ContentLength is > MaxResponseBytes)
            {
                throw new InvalidOperationException("BODS response is larger than the 64 MiB limit.");
            }

            await using var input = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
            using var output = new MemoryStream();
            var buffer = new byte[81920];
            int read;
            while ((read = await input.ReadAsync(buffer.AsMemory(), ct).ConfigureAwait(false)) != 0)
            {
                if (output.Length + read > MaxResponseBytes)
                {
                    throw new InvalidOperationException("BODS response is larger than the 64 MiB limit.");
                }

                await output.WriteAsync(buffer.AsMemory(0, read), ct).ConfigureAwait(false);
            }
            body = output.ToArray();
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            var message = $"{ex.GetType().Name}: {Redact(ex.Message, apiKey)}";
            log.LogWarning("BODS datafeed request failed. {Error}", message);
            status.RecordFailure(time.GetUtcNow(), null, message);
            return failed;
        }

        // Archive first so a parser bug never loses data. An archive failure must not stop the live feed.
        try
        {
            await archive.AppendAsync(fetchedAt, body).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            log.LogError(ex, "Failed to archive a {Bytes}-byte BODS response.", body.Length);
        }

        SiriVmDelivery delivery;
        try
        {
            using var stream = new MemoryStream(body, writable: false);
            delivery = SiriVmParser.Parse(stream);
        }
        catch (Exception ex) when (ex is System.Xml.XmlException or InvalidOperationException or FormatException)
        {
            var message = $"{ex.GetType().Name}: {Redact(ex.Message, apiKey)}";
            log.LogError("Could not parse a {Bytes}-byte BODS response (archived). {Error}", body.Length, message);
            status.RecordFailure(fetchedAt, 200, "parse failed: " + message);
            return failed;
        }

        status.RecordSuccess(fetchedAt, 200);
        Observe(delivery, body.Length, fetchedAt);
        return new PollResult(new PingBatch(fetchedAt, delivery.Pings), delivery.ShortestPossibleCycle);
    }

    private void Observe(SiriVmDelivery delivery, int bytes, DateTimeOffset fetchedAt)
    {
        var box = scope.Value.BoundingBox;
        var outside = delivery.Pings.Count(p =>
            p.Lat < box.MinLat || p.Lat > box.MaxLat || p.Lon < box.MinLon || p.Lon > box.MaxLon);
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

        foreach (var ping in delivery.Pings)
        {
            _operatorPings[ping.Vehicle.Operator] = _operatorPings.GetValueOrDefault(ping.Vehicle.Operator) + 1;
        }

        _batchesSinceSummary++;
        if (fetchedAt - _lastSummary >= SummaryEvery)
        {
            log.LogInformation("BODS pings per operator over {Batches} batches: {Operators}",
                _batchesSinceSummary,
                string.Join(", ", _operatorPings.OrderByDescending(kv => kv.Value).Select(kv => $"{kv.Key}={kv.Value}")));
            _operatorPings.Clear();
            _batchesSinceSummary = 0;
            _lastSummary = fetchedAt;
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
