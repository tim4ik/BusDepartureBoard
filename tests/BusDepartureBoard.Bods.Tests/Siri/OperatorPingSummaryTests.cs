using BusDepartureBoard.Bods.Siri;
using BusDepartureBoard.Domain;

namespace BusDepartureBoard.Bods.Tests.Siri;

public class OperatorPingSummaryTests
{
    private static readonly DateTimeOffset Start = new(2026, 11, 23, 12, 0, 0, TimeSpan.Zero);

    private static VehiclePing Ping(string op, string vehicle) =>
        new(new VehicleId(op, vehicle), Start, 53.95, -1.05, null, null, null, null, null, null, null, null);

    [Fact]
    public void Nothing_is_due_before_the_interval_has_passed()
    {
        var summary = new OperatorPingSummary(TimeSpan.FromMinutes(1), Start);
        summary.Add([Ping("FYOR", "a")]);

        Assert.False(summary.TryTake(Start.AddSeconds(59), out _, out _));
    }

    [Fact]
    public void A_summary_lists_operators_busiest_first_and_counts_the_batches()
    {
        var summary = new OperatorPingSummary(TimeSpan.FromMinutes(1), Start);
        summary.Add([Ping("EYMS", "a"), Ping("FYOR", "b"), Ping("FYOR", "c")]);
        summary.Add([Ping("FYOR", "b")]);

        Assert.True(summary.TryTake(Start.AddMinutes(1), out var batches, out var operators));
        Assert.Equal(2, batches);
        Assert.Equal("FYOR=3, EYMS=1", operators);
    }

    [Fact]
    public void Taking_a_summary_starts_a_new_interval_with_empty_counts()
    {
        var summary = new OperatorPingSummary(TimeSpan.FromMinutes(1), Start);
        summary.Add([Ping("FYOR", "a")]);
        Assert.True(summary.TryTake(Start.AddMinutes(1), out _, out _));

        summary.Add([Ping("EYMS", "b")]);
        Assert.False(summary.TryTake(Start.AddSeconds(90), out _, out _));
        Assert.True(summary.TryTake(Start.AddMinutes(2), out var batches, out var operators));
        Assert.Equal((1, "EYMS=1"), (batches, operators));
    }
}
