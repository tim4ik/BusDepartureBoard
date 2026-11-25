namespace BusDepartureBoard.Storage;

/// <summary>Bound from <c>BusEta:Database</c>.</summary>
public sealed record DatabaseOptions
{
    public const string Section = "BusEta:Database";
    public string Path { get; init; } = "data/buseta.db";
}
