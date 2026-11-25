using System.Net;
using BusDepartureBoard.Bods;
using BusDepartureBoard.Bods.Gtfs;
using BusDepartureBoard.Bods.Naptan;
using BusDepartureBoard.Bods.Siri;
using BusDepartureBoard.Domain;
using Microsoft.Extensions.Options;

namespace BusDepartureBoard.ApiService.Http;

/// <summary>The two HTTP clients that talk to BODS, each opted out of the Aspire defaults for its own reason.</summary>
public static class BodsHttpClientExtensions
{
    public static IServiceCollection AddBodsHttpClients(this IServiceCollection services)
    {
        // RemoveAllResilienceHandlers is marked experimental (EXTEXP0001) but is the supported way to opt one client out of
        // the defaults.
#pragma warning disable EXTEXP0001
        services.AddHttpClient<IPositionSource, BodsSiriVmSource>((sp, client) =>
            {
                var bods = Bods(sp);
                client.BaseAddress = new Uri(bods.BaseUrl);
                client.Timeout = bods.RequestTimeout;
            })
            .ConfigurePrimaryHttpMessageHandler(CreateDecompressingHandler)
            // BODS takes the key as a query parameter, so never log request URLs. Also check OpenTelemetry's url.full redaction.
            .RemoveAllLoggers()
            // The poller repeats every few seconds anyway, so the next tick is the retry: no retries or circuit breaker here.
            .RemoveAllResilienceHandlers();

        // The GTFS zip is ~230 MB: the standard resilience handler's ~30 s total timeout would kill it, so this client has
        // none. Loaded once at startup, so a failure falls back to the cached zip rather than retrying. The URL holds no secret.
        services.AddHttpClient<GtfsCache>((sp, client) => client.Timeout = Bods(sp).GtfsDownloadTimeout)
            .ConfigurePrimaryHttpMessageHandler(CreateDecompressingHandler)
            .RemoveAllResilienceHandlers();

        // NaPTAN stop detail: small CSVs (a few hundred KB per area) fetched at startup at most weekly. Failure only means the
        // stops go without a street and indicator, so no retries either.
        services.AddHttpClient<NaptanCache>((sp, client) => client.Timeout = Bods(sp).NaptanDownloadTimeout)
            .ConfigurePrimaryHttpMessageHandler(CreateDecompressingHandler)
            .RemoveAllResilienceHandlers();
#pragma warning restore EXTEXP0001

        return services;
    }

    private static BodsOptions Bods(IServiceProvider sp) => sp.GetRequiredService<IOptions<BodsOptions>>().Value;

    private static SocketsHttpHandler CreateDecompressingHandler() => new()
    {
        AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate | DecompressionMethods.Brotli,
    };
}
