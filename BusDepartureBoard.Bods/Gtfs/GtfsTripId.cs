namespace BusDepartureBoard.Bods.Gtfs;

/// <summary>Trip ids in the network are namespaced by feed so another source could be added later.</summary>
internal static class GtfsTripId
{
    public const string Prefix = "bods:";

    public static string From(string gtfsTripId) => Prefix + gtfsTripId;
}
