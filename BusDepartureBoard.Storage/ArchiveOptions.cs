namespace BusDepartureBoard.Storage;

/// <summary>Bound from <c>BusEta:Archive</c>.</summary>
public sealed class ArchiveOptions
{
    public const string Section = "BusEta:Archive";
    public string Directory { get; set; } = "data/raw";
    public int RetentionDays { get; set; } = 30;
}
