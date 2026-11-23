namespace BusDepartureBoard.Domain;

public sealed class BoundingBox
{
    public double MinLat { get; set; }
    public double MaxLat { get; set; }
    public double MinLon { get; set; }
    public double MaxLon { get; set; }
}

/// <summary>Bound from <c>BusEta:Scope</c>. Scope is configuration, not code.</summary>
public sealed class ScopeOptions
{
    public const string Section = "BusEta:Scope";
    public string Name { get; set; } = "york";
    public BoundingBox BoundingBox { get; set; } = new();
    public string Operators { get; set; } = "*";
}
