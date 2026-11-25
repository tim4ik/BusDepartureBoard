using System.Globalization;

namespace BusDepartureBoard.Replay.Join;

/// <summary>
/// <c>join-audit &lt;archiveDir | response.xml&gt; &lt;gtfs.zip&gt; [--date yyyy-MM-dd] [--config appsettings.json]</c>.
/// <see cref="ConfigPath"/> is where the scope box and time zone come from; null means look for the API's own file.
/// </summary>
internal sealed record JoinAuditArgs(string Source, string ZipPath, DateOnly? Date, string? ConfigPath)
{
    public const string Usage =
        "Usage: join-audit <archiveDir | response.xml> <gtfs.zip> [--date yyyy-MM-dd] [--config appsettings.json]";

    /// <summary>Returns null, with the reason in <paramref name="error"/>, when the arguments are not usable.</summary>
    public static JoinAuditArgs? Parse(string[] args, out string? error)
    {
        error = null;
        var positional = new List<string>();
        DateOnly? date = null;
        string? config = null;

        for (var i = 0; i < args.Length; i++)
        {
            switch (args[i])
            {
                case "--date" or "--config" when i + 1 >= args.Length:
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
                case "--config":
                    config = args[++i];
                    break;
                default:
                    positional.Add(args[i]);
                    break;
            }
        }

        if (positional.Count != 2)
        {
            error = Usage;
            return null;
        }

        return new JoinAuditArgs(positional[0], positional[1], date, config);
    }
}
