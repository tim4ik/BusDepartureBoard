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
        var parsed = AuditArgs.Parse(args, ["--stop", "--out"], out error);
        if (parsed is null)
        {
            return null;
        }

        var stops = parsed.All("--stop");
        if (parsed.Positional.Count != 2 || parsed.Date is not { } date || stops.Count == 0)
        {
            error = Usage;
            return null;
        }

        return new BoardAuditArgs(
            parsed.Positional[0], parsed.Positional[1], date, stops, parsed.Last("--out") ?? DefaultOutDir, parsed.Config);
    }
}
