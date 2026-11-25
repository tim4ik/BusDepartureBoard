using System.IO.Compression;
using System.Net;
using System.Net.Http.Headers;
using BusDepartureBoard.Bods.Gtfs;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace BusDepartureBoard.Bods.Tests.Gtfs;

public sealed class GtfsCacheTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "gtfs-cache-" + Guid.NewGuid().ToString("N"));

    private sealed class Handler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        public List<HttpRequestMessage> Requests { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Requests.Add(request);
            return Task.FromResult(respond(request));
        }
    }

    private GtfsCache Cache(Handler handler, string url = "https://example.org/gtfs.zip") =>
        new(new HttpClient(handler),
            Options.Create(new BodsOptions { GtfsUrl = url, GtfsCacheDirectory = _dir }),
            NullLogger<GtfsCache>.Instance);

    private static byte[] ZipBytes(string marker)
    {
        using var ms = new MemoryStream();
        using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var name in new[] { "stops.txt", "trips.txt", "stop_times.txt" })
            {
                using var w = new StreamWriter(zip.CreateEntry(name).Open());
                w.Write(marker);
            }
        }

        return ms.ToArray();
    }

    private static HttpResponseMessage Ok(byte[] body, string? etag = null)
    {
        var response = new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(body) };
        if (etag is not null)
        {
            response.Headers.ETag = new EntityTagHeaderValue(etag);
        }

        return response;
    }

    private static string Marker(string zipPath)
    {
        using var zip = ZipFile.OpenRead(zipPath);
        using var reader = new StreamReader(zip.GetEntry("stops.txt")!.Open());
        return reader.ReadToEnd();
    }

    [Fact]
    public async Task Downloads_the_zip_and_leaves_no_temp_file()
    {
        var handler = new Handler(_ => Ok(ZipBytes("first")));
        var path = await Cache(handler).EnsureAsync(CancellationToken.None);

        Assert.Equal(Path.Combine(_dir, new BodsOptions().GtfsCacheFile), path);
        Assert.Equal("first", Marker(path!));
        Assert.False(File.Exists(path + ".tmp"));
    }

    [Fact]
    public async Task Keeps_the_last_good_zip_when_the_download_fails()
    {
        var calls = 0;
        var handler = new Handler(_ => ++calls == 1
            ? Ok(ZipBytes("good"))
            : new HttpResponseMessage(HttpStatusCode.InternalServerError));
        var cache = Cache(handler);

        await cache.EnsureAsync(CancellationToken.None);
        var path = await cache.EnsureAsync(CancellationToken.None);

        Assert.Equal("good", Marker(path!));
        Assert.False(File.Exists(path + ".tmp"));
    }

    [Fact]
    public async Task Keeps_the_last_good_zip_when_the_download_is_not_a_zip()
    {
        var calls = 0;
        var handler = new Handler(_ => ++calls == 1
            ? Ok(ZipBytes("good"))
            : Ok("<html>Service unavailable</html>"u8.ToArray()));
        var cache = Cache(handler);

        await cache.EnsureAsync(CancellationToken.None);
        var path = await cache.EnsureAsync(CancellationToken.None);

        Assert.Equal("good", Marker(path!));
        Assert.False(File.Exists(path + ".tmp"));
    }

    [Fact]
    public async Task Keeps_the_last_good_zip_when_the_request_throws()
    {
        var calls = 0;
        var handler = new Handler(_ => ++calls == 1
            ? Ok(ZipBytes("good"))
            : throw new HttpRequestException("connection reset"));
        var cache = Cache(handler);

        await cache.EnsureAsync(CancellationToken.None);

        Assert.Equal("good", Marker((await cache.EnsureAsync(CancellationToken.None))!));
    }

    [Fact]
    public async Task Returns_null_when_the_first_download_fails()
    {
        var handler = new Handler(_ => new HttpResponseMessage(HttpStatusCode.NotFound));

        Assert.Null(await Cache(handler).EnsureAsync(CancellationToken.None));
    }

    [Fact]
    public async Task Sends_a_conditional_get_and_keeps_the_zip_on_304()
    {
        var calls = 0;
        var handler = new Handler(_ => ++calls == 1
            ? Ok(ZipBytes("v1"), "\"abc\"")
            : new HttpResponseMessage(HttpStatusCode.NotModified));
        var cache = Cache(handler);

        await cache.EnsureAsync(CancellationToken.None);
        var path = await cache.EnsureAsync(CancellationToken.None);

        Assert.Empty(handler.Requests[0].Headers.IfNoneMatch);
        Assert.Equal("\"abc\"", Assert.Single(handler.Requests[1].Headers.IfNoneMatch).Tag);
        Assert.Equal("v1", Marker(path!));
    }

    [Fact]
    public async Task Replaces_the_zip_when_the_server_has_a_newer_one()
    {
        var calls = 0;
        var handler = new Handler(_ => Ok(ZipBytes("v" + ++calls)));
        var cache = Cache(handler);

        await cache.EnsureAsync(CancellationToken.None);

        Assert.Equal("v2", Marker((await cache.EnsureAsync(CancellationToken.None))!));
    }

    [Fact]
    public async Task Uses_the_cached_zip_when_no_url_is_configured()
    {
        Directory.CreateDirectory(_dir);
        File.WriteAllBytes(Path.Combine(_dir, new BodsOptions().GtfsCacheFile), ZipBytes("local"));
        var handler = new Handler(_ => throw new InvalidOperationException("must not call the network"));

        var path = await Cache(handler, url: "").EnsureAsync(CancellationToken.None);

        Assert.Equal("local", Marker(path!));
        Assert.Empty(handler.Requests);
    }

    [Fact]
    public async Task Cancellation_is_not_swallowed()
    {
        var handler = new Handler(_ => Ok(ZipBytes("x")));
        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Cache(handler).EnsureAsync(cts.Token));
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(_dir, recursive: true);
        }
        catch (IOException)
        {
        }
    }
}
