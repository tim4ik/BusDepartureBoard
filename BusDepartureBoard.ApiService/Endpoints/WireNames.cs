using BusDepartureBoard.Domain;

namespace BusDepartureBoard.ApiService.Endpoints;

/// <summary>
/// The JSON strings for domain enums. Each is spelled out, never derived from the member name, so renaming an enum member
/// cannot change the wire contract, and a new member fails loudly here instead of going out under a guessed name.
/// </summary>
internal static class WireNames
{
    public static string Source(EtaSource source) => source switch
    {
        EtaSource.Live => "live",
        EtaSource.Inferred => "inferred",
        EtaSource.Schedule => "schedule",
        _ => throw new ArgumentOutOfRangeException(nameof(source), source, "No wire name for this source."),
    };

    public static string State(TrackState state) => state switch
    {
        TrackState.Unmatched => "unmatched",
        TrackState.Matched => "matched",
        TrackState.Stale => "stale",
        TrackState.Lost => "lost",
        TrackState.OffRoute => "offroute",
        _ => throw new ArgumentOutOfRangeException(nameof(state), state, "No wire name for this state."),
    };
}
