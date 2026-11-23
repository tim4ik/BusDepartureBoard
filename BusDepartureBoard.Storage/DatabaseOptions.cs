namespace BusDepartureBoard.Storage;

/// <summary>Bound from <c>BusEta:Database</c>.</summary>
public sealed class DatabaseOptions
{
    public const string Section = "BusEta:Database";
    public string Path { get; set; } = "data/buseta.db";
}
