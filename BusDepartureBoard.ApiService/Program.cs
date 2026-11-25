using System.Threading.Channels;
using BusDepartureBoard.ApiService.Endpoints;
using BusDepartureBoard.ApiService.Hosting;
using BusDepartureBoard.ApiService.Services;
using BusDepartureBoard.Bods;
using BusDepartureBoard.Bods.Gtfs;
using BusDepartureBoard.Domain;
using BusDepartureBoard.Engine.Prediction;
using BusDepartureBoard.Engine.Publishing;
using BusDepartureBoard.Engine.Tracking;
using BusDepartureBoard.Storage;

var builder = WebApplication.CreateBuilder(args);

// Add service defaults & Aspire client integrations.
builder.AddServiceDefaults();

builder.Services.AddProblemDetails();
builder.Services.AddOpenApi();

// Configuration: scope is config, not code. The BODS key comes from BusEta__Bods__ApiKey (user-secrets in development).
builder.Services.Configure<ScopeOptions>(builder.Configuration.GetSection(ScopeOptions.Section));
builder.Services.Configure<BodsOptions>(builder.Configuration.GetSection(BodsOptions.Section));
builder.Services.Configure<ArchiveOptions>(builder.Configuration.GetSection(ArchiveOptions.Section));
builder.Services.Configure<DatabaseOptions>(builder.Configuration.GetSection(DatabaseOptions.Section));

// Clock and time zone. The engine never reads the clock itself; replay swaps in a FakeTimeProvider.
builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddSingleton(TimeZoneInfo.FindSystemTimeZoneById(
    builder.Configuration["BusEta:TimeZone"] ?? "Europe/London"));

// Seams: swap implementations here (Kalman predictor, another database, more operators) without touching other boxes.
builder.Services.AddSingleton<INetworkProvider, BodsGtfsProvider>();
builder.Services.AddSingleton(
    builder.Configuration.GetSection(TrackingOptions.Section).Get<TrackingOptions>() ?? new TrackingOptions());
builder.Services.AddSingleton(
    builder.Configuration.GetSection(PredictionOptions.Section).Get<PredictionOptions>() ?? new PredictionOptions());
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

// Bounded channels, single consumer each, so the engine hot path needs no locks.
builder.Services.AddSingleton(Channel.CreateBounded<PingBatch>(
    new BoundedChannelOptions(64) { SingleReader = true, FullMode = BoundedChannelFullMode.Wait }));
builder.Services.AddSingleton(Channel.CreateBounded<StopPassage>(
    new BoundedChannelOptions(10_000) { SingleReader = true, FullMode = BoundedChannelFullMode.Wait }));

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