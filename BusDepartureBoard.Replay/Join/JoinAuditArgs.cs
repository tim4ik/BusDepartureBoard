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
        var parsed = AuditArgs.Parse(args, [], out error);
        if (parsed is null)
        {
            return null;
        }

        if (parsed.Positional.Count != 2)
        {
            error = Usage;
            return null;
        }

        return new JoinAuditArgs(parsed.Positional[0], parsed.Positional[1], parsed.Date, parsed.Config);
    }
}
