namespace BusDepartureBoard.Domain;

/// <summary>What the last poll of the live feed did. Replaced as a whole, so readers never see a half-written update.</summary>
public sealed record FeedStatusSnapshot(
    DateTimeOffset? LastFetchAt,
    DateTimeOffset? LastSuccessAt,
    int? LastHttpStatus,
    string? LastError,
    int ConsecutiveFailures);

/// <summary>
/// Written by the position source (single writer), read by <c>/healthz</c>. Holds no secrets: errors are stored
/// already redacted, and never contain the request URL.
/// </summary>
public sealed class FeedStatus
{
    private FeedStatusSnapshot _current = new(null, null, null, null, 0);

    public FeedStatusSnapshot Current => Volatile.Read(ref _current);

    public void RecordSuccess(DateTimeOffset at, int httpStatus) =>
        Volatile.Write(ref _current, new FeedStatusSnapshot(at, at, httpStatus, null, 0));

    public void RecordFailure(DateTimeOffset at, int? httpStatus, string error)
    {
        var prior = Current;
        Volatile.Write(ref _current,
            new FeedStatusSnapshot(at, prior.LastSuccessAt, httpStatus, error, prior.ConsecutiveFailures + 1));
    }
}
