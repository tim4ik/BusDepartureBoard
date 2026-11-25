using System.Globalization;
using BusDepartureBoard.Domain;

namespace BusDepartureBoard.Replay.Track;

/// <summary>
/// <c>track-audit &lt;archiveDir&gt; &lt;gtfs.zip&gt; --date yyyy-MM-dd [--vehicle OP:REF ...] [--out dir] [--config appsettings.json]</c>.
/// </summary>
internal sealed record TrackAuditArgs(
    string ArchiveDir,
    string ZipPath,
    DateOnly Date,
    IReadOnlyList<VehicleId> Vehicles,
    string OutDir,
    string? ConfigPath)
{
    public const string Usage =
        "Usage: track-audit <archiveDir> <gtfs.zip> --date yyyy-MM-dd [--vehicle OP:REF ...] [--out dir] [--config appsettings.json]";

    public const string DefaultOutDir = "track-audit";

    /// <summary>Returns null, with the reason in <paramref name="error"/>, when the arguments are not usable.</summary>
    public static TrackAuditArgs? Parse(string[] args, out string? error)
    {
        error = null;
        var positional = new List<string>();
        var vehicles = new List<VehicleId>();
        DateOnly? date = null;
        string? config = null;
        var outDir = DefaultOutDir;

        for (var i = 0; i < args.Length; i++)
        {
            switch (args[i])
            {
                case "--date" or "--config" or "--vehicle" or "--out" when i + 1 >= args.Length:
                    error = $"{args[i]} needs a value.";
                    return null;
                case "--date":
                    if (!DateOnly.TryParseExact(args[++i], "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d))
                    {
                        error = "--date must be yyyy-MM-dd.";
                        return null;
                    }

                    date = d;
                    break;
                case "--vehicle":
                    var text = args[++i];
                    var colon = text.IndexOf(':');
                    if (colon <= 0 || colon == text.Length - 1)
                    {
                        error = "--vehicle must be OP:REF, for example FYOR:123.";
                        return null;
                    }

                    vehicles.Add(new VehicleId(text[..colon], text[(colon + 1)..]));
                    break;
                case "--out":
                    outDir = args[++i];
                    break;
                case "--config":
                    config = args[++i];
                    break;
                default:
                    positional.Add(args[i]);
                    break;
            }
        }

        if (positional.Count != 2 || date is null)
        {
            error = Usage;
            return null;
        }

        return new TrackAuditArgs(positional[0], positional[1], date.Value, vehicles, outDir, config);
    }
}
