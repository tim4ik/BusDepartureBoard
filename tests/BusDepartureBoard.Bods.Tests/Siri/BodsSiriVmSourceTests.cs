using System.Globalization;
using System.Net;
using System.Text;
using BusDepartureBoard.Bods.Siri;
using BusDepartureBoard.Domain;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;

namespace BusDepartureBoard.Bods.Tests.Siri;

public class BodsSiriVmSourceTests
{
    private const string Key = "SECRET-KEY-123";

    private static string Xml(int pings = 1, string cycle = "PT5S", double lat = 53.95, double lon = -1.08) => $"""
        <Siri xmlns="http://www.siri.org.uk/siri"><ServiceDelivery><ResponseTimestamp>2026-11-23T20:00:00+00:00</ResponseTimestamp>
        <VehicleMonitoringDelivery><ShortestPossibleCycle>{cycle}</ShortestPossibleCycle>
        {string.Concat(Enumerable.Range(0, pings).Select(i => $"""
        <VehicleActivity><RecordedAtTime>2026-11-23T19:59:50+00:00</RecordedAtTime><MonitoredVehicleJourney>
        <OperatorRef>FYOR</OperatorRef><VehicleRef>V{i}</VehicleRef>
        <VehicleLocation><Longitude>{lon.ToString(CultureInfo.InvariantCulture)}</Longitude><Latitude>{lat.ToString(CultureInfo.InvariantCulture)}</Latitude></VehicleLocation>
        </MonitoredVehicleJourney></VehicleActivity>
        """))}
        </VehicleMonitoringDelivery></ServiceDelivery></Siri>
        """;

    private sealed class FakeHandler(FakeTimeProvider clock, Func<int, HttpResponseMessage> respond) : HttpMessageHandler
    {
        public List<(DateTimeOffset At, Uri Uri)> Requests { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Requests.Add((clock.GetUtcNow(), request.RequestUri!));
            return Task.FromResult(respond(Requests.Count));
        }
    }

    private sealed class Archive : IRawArchive
    {
        public List<(DateTimeOffset At, byte[] Body)> Records { get; } = [];
        public List<string> Events { get; } = [];

        public Task AppendAsync(DateTimeOffset fetchedAt, ReadOnlyMemory<byte> body)
        {
            Records.Add((fetchedAt, body.ToArray()));
            Events.Add("archive");
            return Task.CompletedTask;
        }
    }

    private sealed class CapturingLogger<T> : ILogger<T>
    {
        public List<(LogLevel Level, string Message)> Entries { get; } = [];
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter) =>
            Entries.Add((logLevel, formatter(state, exception) + (exception is null ? "" : " | " + exception)));
    }

    private sealed class Harness
    {
        public FakeTimeProvider Clock { get; } = new(new DateTimeOffset(2026, 11, 23, 12, 0, 0, TimeSpan.Zero));
        public Archive Archive { get; } = new();
        public CapturingLogger<BodsSiriVmSource> Log { get; } = new();
        public FeedStatus Status { get; } = new();
        public FakeHandler Handler { get; }
        public BodsSiriVmSource Source { get; }

        public Harness(Func<int, HttpResponseMessage> respond, int pollSeconds = 15, string operators = "*")
        {
            Handler = new FakeHandler(Clock, respond);
            Source = new BodsSiriVmSource(
                new HttpClient(Handler) { BaseAddress = new Uri("https://data.example/") },
                Archive,
                Clock,
                Options.Create(new BodsOptions { ApiKey = Key, PollSeconds = pollSeconds }),
                Options.Create(new ScopeOptions
                {
                    Operators = operators,
                    BoundingBox = new BoundingBox { MinLat = 53.90, MaxLat = 54.02, MinLon = -1.20, MaxLon = -0.98 },
                }),
                Status,
                TimeZoneInfo.Utc,
                Log);
        }

        /// <summary>Pulls <paramref name="count"/> batches, advancing the fake clock in 1 s steps while the source waits.</summary>
        public async Task<List<PingBatch>> TakeAsync(int count, int maxSeconds = 1000)
        {
            var batches = new List<PingBatch>();
            using var cts = new CancellationTokenSource();
            await using var e = Source.ReadAsync(cts.Token).GetAsyncEnumerator(cts.Token);

            // The loop only ends once the source has produced `count` batches; failed polls yield nothing.
            var pending = e.MoveNextAsync().AsTask();
            for (var s = 0; s < maxSeconds && batches.Count < count; s++)
            {
                if (pending.IsCompleted)
                {
                    Assert.True(await pending);
                    batches.Add(e.Current);
                    if (batches.Count < count)
                    {
                        pending = e.MoveNextAsync().AsTask();
                    }
                }
                else
                {
                    await Task.Delay(1); // let the source reach its Task.Delay
                    Clock.Advance(TimeSpan.FromSeconds(1));
                }
            }

            cts.Cancel();
            return batches;
        }
    }

    private static HttpResponseMessage Ok(string xml) => new(HttpStatusCode.OK)
    {
        Content = new ByteArrayContent(Encoding.UTF8.GetBytes(xml)),
    };

    [Fact]
    public async Task Query_string_is_exact_under_a_comma_decimal_culture()
    {
        var saved = CultureInfo.CurrentCulture;
        CultureInfo.CurrentCulture = new CultureInfo("de-DE");
        try
        {
            var h = new Harness(_ => Ok(Xml()));
            await h.TakeAsync(1);

            Assert.Equal(
                $"/api/v1/datafeed/?boundingBox=-1.2,53.9,-0.98,54.02&api_key={Key}",
                h.Handler.Requests[0].Uri.PathAndQuery);
        }
        finally
        {
            CultureInfo.CurrentCulture = saved;
        }
    }

    [Fact]
    public async Task OperatorRef_is_added_only_when_operators_are_restricted()
    {
        var all = new Harness(_ => Ok(Xml()), operators: "*");
        await all.TakeAsync(1);
        var some = new Harness(_ => Ok(Xml()), operators: "FYOR,EYMS");
        await some.TakeAsync(1);

        Assert.DoesNotContain("operatorRef", all.Handler.Requests[0].Uri.Query);
        Assert.Contains("&operatorRef=FYOR,EYMS&", some.Handler.Requests[0].Uri.Query);
    }

    [Fact]
    public async Task Body_is_archived_before_it_is_parsed_and_yielded()
    {
        var h = new Harness(_ => Ok(Xml(pings: 3)));

        var batches = await h.TakeAsync(1);

        Assert.Equal(3, batches[0].Pings.Count);
        var record = Assert.Single(h.Archive.Records);
        Assert.Equal(batches[0].FetchedAt, record.At);
        Assert.Equal(Xml(pings: 3), Encoding.UTF8.GetString(record.Body));
    }

    [Fact]
    public async Task Unparseable_body_is_still_archived_and_the_poll_is_retried_later()
    {
        var h = new Harness(n => n == 1 ? Ok("<html>maintenance</html>") : Ok(Xml()));

        var batches = await h.TakeAsync(1);

        Assert.Single(batches);
        Assert.Equal(2, h.Archive.Records.Count);
        Assert.Equal("<html>maintenance</html>", Encoding.UTF8.GetString(h.Archive.Records[0].Body));
        Assert.Contains(h.Log.Entries, e => e.Level == LogLevel.Error && e.Message.Contains("could not parse", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task Non_200_is_not_archived_and_backs_off_exponentially_up_to_two_minutes()
    {
        var h = new Harness(n => n <= 8 ? new HttpResponseMessage(HttpStatusCode.InternalServerError) : Ok(Xml()));

        await h.TakeAsync(1);

        var gaps = h.Handler.Requests.Zip(h.Handler.Requests.Skip(1), (a, b) => (b.At - a.At).TotalSeconds).ToArray();
        Assert.Equal(new[] { 30d, 60, 120, 120, 120, 120, 120, 120 }[..gaps.Length], gaps.Select(g => Math.Round(g)));
        Assert.Single(h.Archive.Records); // only the final 200
        Assert.Contains(h.Log.Entries, e => e.Message.Contains("HTTP 500", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Poll_rate_is_fixed_and_resets_after_a_failure()
    {
        var h = new Harness(n => n == 2 ? new HttpResponseMessage(HttpStatusCode.BadGateway) : Ok(Xml()), pollSeconds: 15);

        await h.TakeAsync(3);

        var gaps = h.Handler.Requests.Zip(h.Handler.Requests.Skip(1), (a, b) => (b.At - a.At).TotalSeconds).Select(g => Math.Round(g)).ToArray();
        Assert.Equal(new[] { 15d, 30, 15 }, gaps); // ok, fail (backoff 2x), recover at 2x then normal cadence
    }

    [Fact]
    public async Task Interval_is_the_longer_of_PollSeconds_and_ShortestPossibleCycle()
    {
        var h = new Harness(_ => Ok(Xml(cycle: "PT40S")), pollSeconds: 15);

        await h.TakeAsync(3);

        var gaps = h.Handler.Requests.Zip(h.Handler.Requests.Skip(1), (a, b) => (b.At - a.At).TotalSeconds).Select(g => Math.Round(g));
        Assert.All(gaps, g => Assert.Equal(40, g));
    }

    [Fact]
    public async Task Pings_outside_the_box_are_warned_about()
    {
        var h = new Harness(_ => Ok(Xml(pings: 2, lat: 53.4, lon: -2.9))); // Liverpool, not York

        await h.TakeAsync(1);

        Assert.Contains(h.Log.Entries, e => e.Level == LogLevel.Warning && e.Message.Contains("2 of 2 pings lie outside", StringComparison.Ordinal));
    }

    [Fact]
    public async Task One_information_line_per_batch_reports_the_numbers()
    {
        var h = new Harness(_ => Ok(Xml(pings: 2)));

        await h.TakeAsync(1);

        var line = Assert.Single(h.Log.Entries, e => e.Level == LogLevel.Information && e.Message.StartsWith("BODS batch", StringComparison.Ordinal));
        Assert.Contains("2 pings", line.Message, StringComparison.Ordinal);
        Assert.Contains("0 outside box", line.Message, StringComparison.Ordinal);
        Assert.Contains("feed lag", line.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Operator_summary_is_logged_every_minute()
    {
        var h = new Harness(_ => Ok(Xml(pings: 2)), pollSeconds: 15);

        await h.TakeAsync(6);

        Assert.Contains(h.Log.Entries, e => e.Message.StartsWith("BODS pings per operator", StringComparison.Ordinal) && e.Message.Contains("FYOR=", StringComparison.Ordinal));
    }

    [Fact]
    public async Task The_api_key_never_appears_in_logs_or_feed_status()
    {
        var h = new Harness(n => n switch
        {
            1 => new HttpResponseMessage(HttpStatusCode.Unauthorized),
            2 => throw new HttpRequestException($"connection reset for https://data.example/x?api_key={Key}"),
            3 => Ok($"<html>{Key} is not xml"),
            _ => Ok(Xml()),
        });

        await h.TakeAsync(1);

        Assert.All(h.Log.Entries, e => Assert.DoesNotContain(Key, e.Message, StringComparison.Ordinal));
        var status = h.Status.Current;
        Assert.DoesNotContain(Key, status.LastError ?? "", StringComparison.Ordinal);
        Assert.Equal(0, status.ConsecutiveFailures);
        Assert.Equal(200, status.LastHttpStatus);
    }

    [Fact]
    public async Task Feed_status_records_failures_then_clears_on_success()
    {
        var statuses = new List<FeedStatusSnapshot>();
        Harness? h = null;
        h = new Harness(n =>
        {
            statuses.Add(h!.Status.Current);
            return n <= 2 ? new HttpResponseMessage(HttpStatusCode.ServiceUnavailable) : Ok(Xml());
        });

        await h.TakeAsync(1);

        Assert.Equal(2, statuses[2].ConsecutiveFailures);
        Assert.Equal(503, statuses[2].LastHttpStatus);
        Assert.Equal(0, h.Status.Current.ConsecutiveFailures);
        Assert.NotNull(h.Status.Current.LastSuccessAt);
    }

    [Fact]
    public async Task Without_an_api_key_nothing_is_polled()
    {
        var clock = new FakeTimeProvider();
        var handler = new FakeHandler(clock, _ => Ok(Xml()));
        var source = new BodsSiriVmSource(new HttpClient(handler) { BaseAddress = new Uri("https://x/") }, new Archive(), clock,
            Options.Create(new BodsOptions()), Options.Create(new ScopeOptions()), new FeedStatus(), TimeZoneInfo.Utc,
            new CapturingLogger<BodsSiriVmSource>());

        await foreach (var _ in source.ReadAsync(CancellationToken.None))
        {
            Assert.Fail("unexpected batch");
        }

        Assert.Empty(handler.Requests);
    }
}
