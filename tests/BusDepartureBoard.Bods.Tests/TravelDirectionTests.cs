using BusDepartureBoard.Domain;

namespace BusDepartureBoard.Bods.Tests;

public class TravelDirectionTests
{
    [Theory]
    [InlineData("0", TravelDirection.Outbound)]
    [InlineData("1", TravelDirection.Inbound)]
    [InlineData(" 1 ", TravelDirection.Inbound)]
    [InlineData("2", null)]
    [InlineData("", null)]
    [InlineData(null, null)]
    public void Gtfs_direction_id_maps_to_a_direction_or_none(string? text, TravelDirection? expected) =>
        Assert.Equal(expected, TravelDirections.FromGtfs(text));

    [Theory]
    [InlineData("outbound", TravelDirection.Outbound)]
    [InlineData("Inbound", TravelDirection.Inbound)]
    [InlineData("INBOUND ", TravelDirection.Inbound)]
    [InlineData("clockwise", null)]
    [InlineData("1", null)]
    [InlineData(null, null)]
    public void Siri_direction_ref_maps_to_a_direction_or_none(string? text, TravelDirection? expected) =>
        Assert.Equal(expected, TravelDirections.FromSiri(text));

    [Fact]
    public void The_two_feeds_agree_on_the_pairing_the_join_audit_found()
    {
        Assert.Equal(TravelDirections.FromGtfs("1"), TravelDirections.FromSiri("inbound"));
        Assert.Equal(TravelDirections.FromGtfs("0"), TravelDirections.FromSiri("outbound"));
    }
}
