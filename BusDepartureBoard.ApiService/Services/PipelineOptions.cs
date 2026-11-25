namespace BusDepartureBoard.ApiService.Services;

/// <summary>
/// Sizes and intervals of the poller → engine → passage writer pipeline. Bound from <c>BusEta:Pipeline</c>; the defaults
/// are the starting values.
/// </summary>
public sealed record PipelineOptions
{
    public const string Section = "BusEta:Pipeline";

    /// <summary>
    /// Feed batches waiting for the engine. The poller waits when it is full, so this only absorbs a slow tick; it never
    /// drops a batch.
    /// </summary>
    public int BatchCapacity { get; init; } = 64;

    /// <summary>
    /// Stop passages waiting for the database. When it is full, new passages are dropped and counted rather than stalling the
    /// tick: the raw archive can rebuild them, a frozen board cannot be undone.
    /// </summary>
    public int PassageCapacity { get; init; } = 10_000;

    /// <summary>The most passages written in one transaction.</summary>
    public int PassageWriteBatch { get; init; } = 500;

    /// <summary>How often the per-operator match counters are logged.</summary>
    public TimeSpan StatsInterval { get; init; } = TimeSpan.FromMinutes(1);

    /// <summary>How long to wait before trying again after a new service day's network came back empty.</summary>
    public TimeSpan NetworkReloadRetry { get; init; } = TimeSpan.FromMinutes(15);
}
