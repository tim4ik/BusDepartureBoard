using BusDepartureBoard.Domain;
using BusDepartureBoard.Engine.Prediction;
using BusDepartureBoard.Engine.Tracking;
using Microsoft.Extensions.Configuration;

namespace BusDepartureBoard.Replay;

/// <summary>
/// The scope box, time zone and every threshold the API runs with, read from the same appsettings so the audits never
/// drift from it.
/// </summary>
internal sealed record ScopeConfig(
    ScopeOptions Scope,
    TimeZoneInfo Zone,
    TrackingOptions Tracking,
    PredictionOptions Prediction,
    BlockLinkOptions BlockLinks)
{
    private static readonly string[] ApiSettingsPath = ["BusDepartureBoard.ApiService", "appsettings.json"];

    /// <summary>
    /// Loads <paramref name="path"/>, or the API's appsettings.json found by walking up from the working directory. A missing
    /// file or a missing or unknown time zone is an <see cref="ArgumentException"/>.
    /// </summary>
    public static ScopeConfig Load(string? path)
    {
        path ??= FindApiSettings() ?? throw new ArgumentException(
            "Could not find BusDepartureBoard.ApiService/appsettings.json; pass --config <appsettings.json>.");
        if (!File.Exists(path))
        {
            throw new ArgumentException($"Config file not found: {path}");
        }

        var config = new ConfigurationBuilder().AddJsonFile(Path.GetFullPath(path), optional: false).Build();
        var scope = Bind<ScopeOptions>(config, ScopeOptions.Section);
        TimeZoneInfo zone;
        try
        {
            zone = scope.FindTimeZone();
        }
        catch (Exception ex) when (ex is InvalidOperationException or TimeZoneNotFoundException)
        {
            throw new ArgumentException($"{path}: {ex.Message}", ex);
        }

        return new ScopeConfig(
            scope,
            zone,
            Bind<TrackingOptions>(config, TrackingOptions.Section),
            Bind<PredictionOptions>(config, PredictionOptions.Section),
            Bind<BlockLinkOptions>(config, BlockLinkOptions.Section));
    }

    private static T Bind<T>(IConfiguration config, string section) where T : new() =>
        config.GetSection(section).Get<T>() ?? new T();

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
