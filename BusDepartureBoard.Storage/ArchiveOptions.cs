namespace BusDepartureBoard.Storage;

/// <summary>Bound from <c>BusEta:Archive</c>.</summary>
public sealed record ArchiveOptions
{
    public const string Section = "BusEta:Archive";
    public string Directory { get; init; } = "data/raw";
    public int RetentionDays { get; init; } = 30;
}
