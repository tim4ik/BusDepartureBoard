using System.Net;
using System.Text;
using BusDepartureBoard.Bods.Naptan;
using BusDepartureBoard.Domain;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;

namespace BusDepartureBoard.Bods.Tests.Naptan;

public sealed class NaptanTests : IDisposable
{
    private const string Header =
        "ATCOCode,NaptanCode,CommonName,Landmark,Street,Indicator,Bearing,LocalityName,Status";

    // As NaPTAN writes them: a quoted name with a comma, placeholders, an inactive stop and a stop with nothing.
    private static readonly string Csv = string.Join('\n',
        Header,
        "3290YYA00000,32900000,Rail Station,Rail Station Interchange,Station Road,Stop RE,N,York,active",
        "3290YYA00001,32900001,\"Alwyne Drive, east\",N/A,Shipton Road,adj,SE,Rawcliffe,active",
        "3290YYA00002,32900002,Closed,N/A,N/A,-,,,inactive",
        "3290YYA00003,32900003,Bare,,,,,,active");

    private readonly string _dir = Path.Combine(Path.GetTempPath(), "naptan-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_dir))
        {
            Directory.Delete(_dir, recursive: true);
        }
    }

    private static Dictionary<string, NaptanStop> Read(string csv) => NaptanStops.Read(new MemoryStream(Encoding.UTF8.GetBytes(csv)));

    [Fact]
    public void Active_stops_are_read_with_their_indicator_street_bearing_and_locality()
    {
        var stops = Read(Csv);

        Assert.Equal(new NaptanStop("Stop RE", "Station Road", "N", "York"), stops["3290YYA00000"]);
        Assert.Equal(new NaptanStop("adj", "Shipton Road", "SE", "Rawcliffe"), stops["3290YYA00001"]);
    }

    [Fact]
    public void Placeholders_and_blanks_read_as_null_and_inactive_stops_are_left_out()
    {
        var stops = Read(Csv);

        Assert.False(stops.ContainsKey("3290YYA00002"));
        Assert.Equal(new NaptanStop(null, null, null, null), stops["3290YYA00003"]);
    }

    [Fact]
    public void A_file_with_no_atco_column_is_rejected()
    {
        Assert.Throws<InvalidDataException>(() => Read("<html>not naptan</html>\nstill not"));
    }

    [Fact]
    public void Area_codes_are_the_distinct_three_digit_prefixes()
    {
        Assert.Equal(["320", "329"], NaptanStops.AreaCodes(["3290YYA00000", "3290YYA00001", "3200XYZ", "GBX1", "ab"]));
    }

    private static Network NetworkWith(params Stop[] stops) => new()
    {
        Version = "v",
        ServiceDate = new DateOnly(2026, 11, 25),
        SourceFileDate = new DateOnly(2026, 11, 24),
        Stops = stops.ToDictionary(s => s.AtcoCode),
        ScopeStops = stops.Select(s => s.AtcoCode).ToHashSet(),
        Operators = new Dictionary<string, string> { ["OP"] = "Op" },
        NextInBlock = new Dictionary<TripRef, TripRef> { [new TripRef("a", new DateOnly(2026, 11, 25))] = new TripRef("b", new DateOnly(2026, 11, 25)) },
    };

    [Fact]
    public void Apply_adds_the_detail_to_known_stops_and_leaves_the_rest_and_the_rest_of_the_network_alone()
    {
        var network = NetworkWith(new Stop("3290YYA00000", "Rail Station", 53.9, -1.0), new Stop("OTHER", "Elsewhere", 53.9, -1.1));

        var enriched = NaptanStops.Apply(network, Read(Csv));

        Assert.Equal(new Stop("3290YYA00000", "Rail Station", 53.9, -1.0, "Stop RE", "Station Road", "N", "York"), enriched.Stops["3290YYA00000"]);
        Assert.Equal(network.Stops["OTHER"], enriched.Stops["OTHER"]);
        AssertSameExceptStops(network, enriched);
    }

    [Fact]
    public void With_nothing_to_add_the_network_is_returned_as_it_is()
    {
        var network = NetworkWith(new Stop("A", "A", 1, 1));

        Assert.Same(network, NaptanStops.Apply(network, new Dictionary<string, NaptanStop>()));
    }

    /// <summary>Guards <see cref="Network.WithStops"/>: a property added to Network and forgotten there would be lost.</summary>
    private static void AssertSameExceptStops(Network original, Network copy)
    {
        foreach (var property in typeof(Network).GetProperties().Where(p => p.Name != nameof(Network.Stops) && p.GetIndexParameters().Length == 0))
        {
            Assert.True(
                Equals(property.GetValue(original), property.GetValue(copy)),
                $"{property.Name} was not carried over by WithStops");
        }
    }

    [Fact]
    public void Every_network_property_has_a_value_in_the_fixture_so_the_copy_check_means_something()
    {
        var network = NetworkWith(new Stop("A", "A", 1, 1));

        var unset = typeof(Network).GetProperties()
            .Where(p => p.GetIndexParameters().Length == 0 && p.GetValue(network) is null)
            .Select(p => p.Name);

        Assert.Empty(unset);
    }

    // --- The cache ------------------------------------------------------------------------------------------------

    private sealed class Handler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        public List<Uri> Requests { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Requests.Add(request.RequestUri!);
            return Task.FromResult(respond(request));
        }
    }

    private static HttpResponseMessage Ok(string body) => new(HttpStatusCode.OK) { Content = new StringContent(body) };

    private (NaptanCache Cache, FakeTimeProvider Time) NewCache(Handler handler, string url = "https://example.org/naptan?area={0}")
    {
        var time = new FakeTimeProvider(DateTimeOffset.UtcNow);
        var cache = new NaptanCache(
            new HttpClient(handler),
            Options.Create(new BodsOptions { NaptanUrl = url, NaptanCacheDirectory = _dir }),
            time, NullLogger<NaptanCache>.Instance);
        return (cache, time);
    }

    [Fact]
    public async Task A_missing_area_is_downloaded_once_and_then_served_from_disk()
    {
        var handler = new Handler(_ => Ok(Csv));
        var (cache, _) = NewCache(handler);

        var first = await cache.LoadAsync(["329"], CancellationToken.None);
        var second = await cache.LoadAsync(["329"], CancellationToken.None);

        Assert.Equal(3, first.Count);
        Assert.Equal(first.Keys.Order(), second.Keys.Order());
        Assert.Equal(["https://example.org/naptan?area=329"], handler.Requests.Select(r => r.ToString()));
        Assert.False(File.Exists(cache.PathFor("329") + ".tmp"));
    }

    [Fact]
    public async Task An_old_file_is_downloaded_again()
    {
        var handler = new Handler(_ => Ok(Csv));
        var (cache, time) = NewCache(handler);
        await cache.LoadAsync(["329"], CancellationToken.None);
        File.SetLastWriteTimeUtc(cache.PathFor("329"), time.GetUtcNow().UtcDateTime.AddDays(-8));

        await cache.LoadAsync(["329"], CancellationToken.None);

        Assert.Equal(2, handler.Requests.Count);
    }

    [Fact]
    public async Task A_failed_or_garbled_download_keeps_the_last_good_file()
    {
        var good = new Handler(_ => Ok(Csv));
        var (cache, time) = NewCache(good);
        await cache.LoadAsync(["329"], CancellationToken.None);
        File.SetLastWriteTimeUtc(cache.PathFor("329"), time.GetUtcNow().UtcDateTime.AddDays(-8));

        foreach (var broken in new[] { new Handler(_ => new HttpResponseMessage(HttpStatusCode.InternalServerError)), new Handler(_ => Ok("<html>oops</html>")) })
        {
            var (again, _) = NewCache(broken);
            var stops = await again.LoadAsync(["329"], CancellationToken.None);

            Assert.Equal(3, stops.Count);
            Assert.Equal(Csv, await File.ReadAllTextAsync(again.PathFor("329")));
        }
    }

    /// <summary>Never answers until the request is cancelled, like a hung server.</summary>
    private sealed class HangingHandler : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            await Task.Delay(Timeout.Infinite, ct);
            throw new InvalidOperationException("unreachable");
        }
    }

    [Fact]
    public async Task A_hung_server_holds_the_load_up_for_the_budget_only_and_once_for_all_areas()
    {
        var cache = new NaptanCache(
            new HttpClient(new HangingHandler()),
            Options.Create(new BodsOptions
            {
                NaptanUrl = "https://example.org/naptan?area={0}",
                NaptanCacheDirectory = _dir,
                NaptanLoadBudget = TimeSpan.FromMilliseconds(300),
            }),
            new FakeTimeProvider(DateTimeOffset.UtcNow), NullLogger<NaptanCache>.Instance);
        var clock = System.Diagnostics.Stopwatch.StartNew();

        var stops = await cache.LoadAsync(["329", "450", "370"], CancellationToken.None);

        Assert.Empty(stops);
        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(5), $"{clock.Elapsed}"); // three areas in turn would be 900 ms or more
    }

    [Fact]
    public async Task With_no_file_and_a_failing_download_there_is_simply_no_detail()
    {
        var (cache, _) = NewCache(new Handler(_ => new HttpResponseMessage(HttpStatusCode.ServiceUnavailable)));

        Assert.Empty(await cache.LoadAsync(["329"], CancellationToken.None));
    }

    [Fact]
    public async Task An_empty_url_switches_the_detail_off_without_a_request()
    {
        var handler = new Handler(_ => Ok(Csv));
        var (cache, _) = NewCache(handler, url: "");

        Assert.Empty(await cache.LoadAsync(["329"], CancellationToken.None));
        Assert.Empty(handler.Requests);
    }
}
