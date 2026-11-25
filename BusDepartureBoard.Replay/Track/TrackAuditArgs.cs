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
        var parsed = AuditArgs.Parse(args, ["--vehicle", "--out"], out error);
        if (parsed is null)
        {
            return null;
        }

        var vehicles = new List<VehicleId>();
        foreach (var text in parsed.All("--vehicle"))
        {
            var colon = text.IndexOf(':');
            if (colon <= 0 || colon == text.Length - 1)
            {
                error = "--vehicle must be OP:REF, for example FYOR:123.";
                return null;
            }

            vehicles.Add(new VehicleId(text[..colon], text[(colon + 1)..]));
        }

        if (parsed.Positional.Count != 2 || parsed.Date is not { } date)
        {
            error = Usage;
            return null;
        }

        return new TrackAuditArgs(
            parsed.Positional[0], parsed.Positional[1], date, vehicles, parsed.Last("--out") ?? DefaultOutDir, parsed.Config);
    }
}
