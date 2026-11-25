using BusDepartureBoard.Replay.Block;
using BusDepartureBoard.Replay.Board;
using BusDepartureBoard.Replay.Join;
using BusDepartureBoard.Replay.Track;

// Replay console: archive -> Engine with a fake clock. Passages and predictions go to a separate output directory.
// Planned usage: BusDepartureBoard.Replay <archiveDir> <outputDir> [--speed 1|max]
//
// Audit usage:   BusDepartureBoard.Replay join-audit <archiveDir | response.xml> <gtfs.zip> [--date yyyy-MM-dd] [--config appsettings.json]
//                BusDepartureBoard.Replay track-audit <archiveDir> <gtfs.zip> --date yyyy-MM-dd [--vehicle OP:REF ...] [--out dir] [--config appsettings.json]
//                BusDepartureBoard.Replay board-audit <archiveDir> <gtfs.zip> --date yyyy-MM-dd --stop ATCO [--stop ATCO ...] [--out dir] [--config appsettings.json]
//                BusDepartureBoard.Replay block-audit <archiveDir> <gtfs.zip> --date yyyy-MM-dd [--config appsettings.json]
if (args.Length > 0 && args[0] is "join-audit" or "track-audit" or "board-audit" or "block-audit")
{
    try
    {
        return args[0] switch
        {
            "join-audit" => await JoinAudit.RunAsync(args[1..]),
            "board-audit" => await BoardAudit.RunAsync(args[1..]),
            "block-audit" => await BlockAudit.RunAsync(args[1..]),
            _ => await TrackAudit.RunAsync(args[1..]),
        };
    }
    catch (ArgumentException ex)
    {
        Console.Error.WriteLine(ex.Message);
        return 2;
    }
}

Console.WriteLine("Replay is not implemented yet (build order block 7).");
return 1;
