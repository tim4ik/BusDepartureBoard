namespace BusDepartureBoard.Domain;

/// <summary>Which way along a route a trip runs. The feeds agree on the pairing: GTFS 0 is outbound, 1 is inbound.</summary>
public enum TravelDirection
{
    Outbound = 0,
    Inbound = 1,
}

/// <summary>Reads direction from the two feeds. Anything else (circular values, blanks) is null: no known direction.</summary>
public static class TravelDirections
{
    /// <summary>GTFS <c>direction_id</c>: <c>0</c> or <c>1</c>.</summary>
    public static TravelDirection? FromGtfs(string? directionId) => directionId?.Trim() switch
    {
        "0" => TravelDirection.Outbound,
        "1" => TravelDirection.Inbound,
        _ => null,
    };

    /// <summary>SIRI <c>DirectionRef</c>: <c>outbound</c> or <c>inbound</c>, in any case. <c>clockwise</c> and the like are null.</summary>
    public static TravelDirection? FromSiri(string? directionRef) => directionRef?.Trim().ToLowerInvariant() switch
    {
        "outbound" => TravelDirection.Outbound,
        "inbound" => TravelDirection.Inbound,
        _ => null,
    };
}
