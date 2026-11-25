namespace BusDepartureBoard.Domain;

public sealed record BoundingBox
{
    public double MinLat { get; init; }
    public double MaxLat { get; init; }
    public double MinLon { get; init; }
    public double MaxLon { get; init; }

    public bool Contains(double lat, double lon) =>
        lat >= MinLat && lat <= MaxLat && lon >= MinLon && lon <= MaxLon;
}

/// <summary>Bound from <c>BusEta:Scope</c>. Scope is configuration, not code.</summary>
public sealed record ScopeOptions
{
    public const string Section = "BusEta:Scope";

    public BoundingBox BoundingBox { get; init; } = new();

    /// <summary>Comma-separated NOCs, or <c>*</c> for all operators. Read it through <see cref="OperatorFilter"/>.</summary>
    public string Operators { get; init; } = "*";

    /// <summary>
    /// The IANA (or Windows) id of the time zone the timetable is written in. Every timetable time and every service date
    /// is read in it. Required: there is no default, so a scope cannot silently run on the wrong clock.
    /// </summary>
    public string? TimeZone { get; init; }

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

    /// <summary>The scope's time zone. Throws when <see cref="TimeZone"/> is not set or names no zone this machine knows.</summary>
    public TimeZoneInfo FindTimeZone() =>
        string.IsNullOrWhiteSpace(TimeZone)
            ? throw new InvalidOperationException($"{Section}:TimeZone is not set.")
            : TimeZoneInfo.FindSystemTimeZoneById(TimeZone);
}
