using System.Globalization;

namespace BusDepartureBoard.Replay.Board;

/// <summary>
/// <c>board-audit &lt;archiveDir&gt; &lt;gtfs.zip&gt; --date yyyy-MM-dd --stop ATCO [--stop ATCO ...] [--out dir] [--config appsettings.json]</c>.
/// </summary>
internal sealed record BoardAuditArgs(
    string ArchiveDir, string ZipPath, DateOnly Date, IReadOnlyList<string> Stops, string OutDir, string? ConfigPath)
{
    public const string Usage =
        "Usage: board-audit <archiveDir> <gtfs.zip> --date yyyy-MM-dd --stop ATCO [--stop ATCO ...] [--out dir] [--config appsettings.json]";

    public const string DefaultOutDir = "board-audit";

    /// <summary>Returns null, with the reason in <paramref name="error"/>, when the arguments are not usable.</summary>
    public static BoardAuditArgs? Parse(string[] args, out string? error)
    {
        error = null;
        var positional = new List<string>();
        var stops = new List<string>();
        DateOnly? date = null;
        string? config = null;
        var outDir = DefaultOutDir;

        for (var i = 0; i < args.Length; i++)
        {
            switch (args[i])
            {
                case "--date" or "--config" or "--stop" or "--out" when i + 1 >= args.Length:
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
                case "--stop":
                    stops.Add(args[++i]);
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

        if (positional.Count != 2 || date is null || stops.Count == 0)
        {
            error = Usage;
            return null;
        }

        return new BoardAuditArgs(positional[0], positional[1], date.Value, stops, outDir, config);
    }
}
