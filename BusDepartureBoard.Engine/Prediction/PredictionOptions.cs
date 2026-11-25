namespace BusDepartureBoard.Engine.Prediction;

/// <summary>
/// Thresholds of the predictor, the boards and the next-trip inference at a terminus. Defaults are the plan's starting
/// values; replay tunes them, so they bind from <c>BusEta:Prediction</c>.
/// </summary>
public sealed record PredictionOptions
{
    public const string Section = "BusEta:Prediction";

    /// <summary>How far ahead each stop's board reaches.</summary>
    public TimeSpan BoardHorizon { get; init; } = TimeSpan.FromMinutes(60);

    /// <summary>A stop is passed once the bus is this far beyond it; a bus within this of a stop is standing at it.</summary>
    public double PassedStopMeters { get; init; } = 30;

    /// <summary>A bus earlier than this is more likely a wrong match than an early bus.</summary>
    public TimeSpan MaxEarlyDelay { get; init; } = TimeSpan.FromMinutes(10);

    /// <summary>A bus later than this is more likely a wrong match than a late bus.</summary>
    public TimeSpan MaxLateDelay { get; init; } = TimeSpan.FromMinutes(60);

    /// <summary>The shortest turnaround at a terminus, unless <see cref="LayoverByOperator"/> names the operator.</summary>
    public TimeSpan MinimumLayover { get; init; } = TimeSpan.FromMinutes(2);

    /// <summary>Per operator (NOC) minimum layover, set from the terminus audit.</summary>
    public Dictionary<string, TimeSpan> LayoverByOperator { get; init; } = [];

    /// <summary>A waiting bus counts as at the terminus within this of the trip's last stop.</summary>
    public double AtTerminusMeters { get; init; } = 300;

    /// <summary>
    /// How long after its last scheduled arrival a trip's passed stops are remembered. Until then the stops a bus already
    /// passed stay off the trip's board, even after the bus is lost; after it the trip has long left every board.
    /// </summary>
    public TimeSpan ForgetPassedTripsAfter { get; init; } = TimeSpan.FromHours(1);

    /// <summary>An inferred trip is dropped when the key has not switched this long after its departure.</summary>
    public TimeSpan InferredDropAfter { get; init; } = TimeSpan.FromMinutes(5);

    /// <summary>Beyond this a spare bus taking over the trip is likelier than the waiting bus running it.</summary>
    public TimeSpan MaxInferredDelay { get; init; } = TimeSpan.FromMinutes(20);

    /// <summary>
    /// The API shows the scheduled time for a live or inferred bus up to this much late: a delay that small is likely to be
    /// caught up. An early bus keeps its real time, since showing the schedule for it would make riders miss it.
    /// </summary>
    public TimeSpan LateGrace { get; init; } = TimeSpan.FromMinutes(2);

    /// <summary>
    /// Operators (NOC) whose waiting buses are inferred onto their next trip; <c>*</c> is all of them. Null (unset) is all of
    /// them too. There is no default list: the configuration binder appends a bound array to an existing one instead of
    /// replacing it, so a default of <c>["*"]</c> could never be narrowed from config.
    /// </summary>
    public string[]? InferNextTripOperators { get; init; }

    public TimeSpan LayoverFor(string op) => LayoverByOperator.TryGetValue(op, out var layover) ? layover : MinimumLayover;

    public bool InfersFor(string op) =>
        InferNextTripOperators is not { } only || only.Contains("*") || only.Contains(op);
}
