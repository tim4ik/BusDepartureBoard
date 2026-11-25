namespace BusDepartureBoard.Domain;

/// <summary>
/// Which way along a route a trip runs. The adapters translate each feed's own encoding into this (GTFS <c>direction_id</c>
/// 0 and SIRI <c>outbound</c> are both <see cref="Outbound"/>), so nothing past them sees the feeds' values.
/// </summary>
public enum TravelDirection
{
    Outbound = 0,
    Inbound = 1,
}
