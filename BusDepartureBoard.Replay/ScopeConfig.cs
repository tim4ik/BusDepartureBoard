using BusDepartureBoard.Domain;
using BusDepartureBoard.Engine.Prediction;
using BusDepartureBoard.Engine.Tracking;
using Microsoft.Extensions.Configuration;

namespace BusDepartureBoard.Replay;

/// <summary>
/// The scope box, time zone and tracking thresholds the API runs with, read from the same appsettings so the audit never
/// drifts from it.
/// </summary>
internal sealed record ScopeConfig(ScopeOptions Scope, TimeZoneInfo Zone, TrackingOptions Tracking)
{
    /// <summary>The board and next-trip thresholds; not part of the deconstruction the older audits use.</summary>
    public PredictionOptions Prediction { get; init; } = new();

    private const string TimeZoneKey = "BusEta:TimeZone";
    private const string DefaultZone = "Europe/London";
    private static readonly string[] ApiSettingsPath = ["BusDepartureBoard.ApiService", "appsettings.json"];

    /// <summary>Loads <paramref name="path"/>, or the API's appsettings.json found by walking up from the working directory.</summary>
    public static ScopeConfig Load(string? path)
    {
        path ??= FindApiSettings() ?? throw new ArgumentException(
            "Could not find BusDepartureBoard.ApiService/appsettings.json; pass --config <appsettings.json>.");
        if (!File.Exists(path))
        {
            throw new ArgumentException($"Config file not found: {path}");
        }

        var config = new ConfigurationBuilder().AddJsonFile(Path.GetFullPath(path), optional: false).Build();
        var scope = config.GetSection(ScopeOptions.Section).Get<ScopeOptions>() ?? new ScopeOptions();
        var zone = TimeZoneInfo.FindSystemTimeZoneById(config[TimeZoneKey] ?? DefaultZone);
        var tracking = config.GetSection(TrackingOptions.Section).Get<TrackingOptions>() ?? new TrackingOptions();
        var prediction = config.GetSection(PredictionOptions.Section).Get<PredictionOptions>() ?? new PredictionOptions();
        return new ScopeConfig(scope, zone, tracking) { Prediction = prediction };
    }

    private static string? FindApiSettings()
    {
        for (var dir = new DirectoryInfo(Directory.GetCurrentDirectory()); dir is not null; dir = dir.Parent)
        {
            var candidate = Path.Combine([dir.FullName, .. ApiSettingsPath]);
            if (File.Exists(candidate))
            {
                return candidate;
            }
        }

        return null;
    }
}
