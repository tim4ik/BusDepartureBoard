using System.Threading.Channels;
using BusDepartureBoard.ApiService.Endpoints;
using BusDepartureBoard.ApiService.Http;
using BusDepartureBoard.ApiService.Services;
using BusDepartureBoard.Bods;
using BusDepartureBoard.Bods.Gtfs;
using BusDepartureBoard.Domain;
using BusDepartureBoard.Engine.Prediction;
using BusDepartureBoard.Engine.Publishing;
using BusDepartureBoard.Engine.Tracking;
using BusDepartureBoard.Storage;
using Microsoft.Extensions.Options;

var builder = WebApplication.CreateBuilder(args);

// Add service defaults & Aspire client integrations.
builder.AddServiceDefaults();

builder.Services.AddProblemDetails();
builder.Services.AddOpenApi();

// Configuration: scope is config, not code. The BODS key comes from BusEta__Bods__ApiKey (user-secrets in development).
builder.Services.Configure<ScopeOptions>(builder.Configuration.GetSection(ScopeOptions.Section));
builder.Services.Configure<BodsOptions>(builder.Configuration.GetSection(BodsOptions.Section));
builder.Services.Configure<BlockLinkOptions>(builder.Configuration.GetSection(BlockLinkOptions.Section));
builder.Services.Configure<ArchiveOptions>(builder.Configuration.GetSection(ArchiveOptions.Section));
builder.Services.Configure<DatabaseOptions>(builder.Configuration.GetSection(DatabaseOptions.Section));
builder.Services.Configure<PipelineOptions>(builder.Configuration.GetSection(PipelineOptions.Section));
builder.Services.Configure<TrackingOptions>(builder.Configuration.GetSection(TrackingOptions.Section));
builder.Services.Configure<PredictionOptions>(builder.Configuration.GetSection(PredictionOptions.Section));

// The engine's options also go in as plain values: Engine knows nothing of Microsoft.Extensions.Options.
builder.Services.AddSingleton(sp => sp.GetRequiredService<IOptions<TrackingOptions>>().Value);
builder.Services.AddSingleton(sp => sp.GetRequiredService<IOptions<PredictionOptions>>().Value);

// Clock and time zone. The engine never reads the clock itself; replay swaps in a FakeTimeProvider. The zone is the
// scope's (BusEta:Scope:TimeZone), required: a missing one fails at startup instead of reading every time wrong.
builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddSingleton(sp => sp.GetRequiredService<IOptions<ScopeOptions>>().Value.FindTimeZone());

// Seams: swap implementations here (Kalman predictor, another database, more operators) without touching other boxes.
builder.Services.AddSingleton<INetworkProvider, BodsGtfsProvider>();
builder.Services.AddSingleton<ITripMatcher, LineOriginTimeMatcher>();
builder.Services.AddSingleton<IEtaPredictor, ScheduleDelayPredictor>();
builder.Services.AddSingleton<IRawArchive, GzipRawArchive>();
builder.Services.AddSingleton<SqliteDatabase>();
builder.Services.AddSingleton<IPassageSink, SqlitePassageSink>();
builder.Services.AddSingleton<FeedStatus>();
builder.Services.AddBodsHttpClients();

// Published state: one reference each, swapped by the engine and read lock-free by API handlers.
builder.Services.AddSingleton<SnapshotHolder>();
builder.Services.AddSingleton<NetworkHolder>();

// Bounded channels, single consumer each, so the engine hot path needs no locks. Writers wait on a full batch channel; the
// engine never waits on the passage channel (see PipelineOptions.PassageCapacity).
builder.Services.AddSingleton(sp => Channel.CreateBounded<PingBatch>(
    new BoundedChannelOptions(sp.GetRequiredService<IOptions<PipelineOptions>>().Value.BatchCapacity)
    {
        SingleReader = true, FullMode = BoundedChannelFullMode.Wait,
    }));
builder.Services.AddSingleton(sp => Channel.CreateBounded<StopPassage>(
    new BoundedChannelOptions(sp.GetRequiredService<IOptions<PipelineOptions>>().Value.PassageCapacity)
    {
        SingleReader = true, FullMode = BoundedChannelFullMode.Wait,
    }));

builder.Services.AddHostedService<PollerService>();
builder.Services.AddHostedService<EngineService>();
builder.Services.AddHostedService<PassageWriterService>();

var app = builder.Build();

// Create the database file and apply pending schema migrations before any hosted service starts writing.
var schemaVersion = app.Services.GetRequiredService<SqliteDatabase>().Migrate();
app.Logger.LogInformation("SQLite schema at version {Version}", schemaVersion);

app.UseExceptionHandler();

if (app.Environment.IsDevelopment())
{
    app.MapOpenApi();
}

app.MapBusEtaApi();
app.MapDefaultEndpoints();

app.Run();
