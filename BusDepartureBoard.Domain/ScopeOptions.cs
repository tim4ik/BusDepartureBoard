namespace BusDepartureBoard.Domain;

public sealed class BoundingBox
{
    public double MinLat { get; set; }
    public double MaxLat { get; set; }
    public double MinLon { get; set; }
    public double MaxLon { get; set; }

    public bool Contains(double lat, double lon) =>
        lat >= MinLat && lat <= MaxLat && lon >= MinLon && lon <= MaxLon;
}

/// <summary>Bound from <c>BusEta:Scope</c>. Scope is configuration, not code.</summary>
public sealed class ScopeOptions
{
    public const string Section = "BusEta:Scope";
    public string Name { get; set; } = "york";
    public BoundingBox BoundingBox { get; set; } = new();

    /// <summary>Comma-separated NOCs, or <c>*</c> for all operators. Read it through <see cref="OperatorFilter"/>.</summary>
    public string Operators { get; set; } = "*";

    /// <summary>The NOCs in <see cref="Operators"/> in the order given, or null when every operator is in scope.</summary>
    public IReadOnlyList<string>? OperatorFilter()
    {
        var text = Operators?.Trim();
        if (string.IsNullOrEmpty(text) || text == "*")
        {
            return null;
        }

        return text.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Distinct(StringComparer.Ordinal)
            .ToArray();
    }
}
