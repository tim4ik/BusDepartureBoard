using System.Text;
using System.Xml;
using BusDepartureBoard.Bods.Siri;
using BusDepartureBoard.Domain;

namespace BusDepartureBoard.Bods.Tests.Siri;

public class SiriVmParserTests
{
    private static SiriVmDelivery ParseText(string xml) => SiriVmParser.Parse(new MemoryStream(Encoding.UTF8.GetBytes(xml)));

    /// <summary>One VehicleActivity wrapped in a delivery; each part can be overridden or removed by the tests.</summary>
    private static string Delivery(string activities, string cycle = "<ShortestPossibleCycle>PT5S</ShortestPossibleCycle>") => $"""
        <Siri xmlns="http://www.siri.org.uk/siri" version="2.0"><ServiceDelivery>
        <ResponseTimestamp>2026-11-23T20:00:00+00:00</ResponseTimestamp>
        <VehicleMonitoringDelivery><ResponseTimestamp>2026-11-23T20:00:00+00:00</ResponseTimestamp>{cycle}
        {activities}
        </VehicleMonitoringDelivery></ServiceDelivery></Siri>
        """;

    private static string Activity(
        string recorded = "<RecordedAtTime>2026-11-23T19:59:50+00:00</RecordedAtTime>",
        string op = "<OperatorRef>FYOR</OperatorRef>",
        string vehicle = "<VehicleRef>VEH1</VehicleRef>",
        string lat = "<Latitude>53.95</Latitude>",
        string lon = "<Longitude>-1.08</Longitude>",
        string bearing = "<Bearing>90</Bearing>",
        string aimed = "<OriginAimedDepartureTime>2026-11-23T19:50:00+00:00</OriginAimedDepartureTime>") => $"""
        <VehicleActivity>{recorded}<ItemIdentifier>x</ItemIdentifier>
        <MonitoredVehicleJourney>
          <LineRef>X46</LineRef><DirectionRef>inbound</DirectionRef>
          <FramedVehicleJourneyRef><DataFrameRef>2026-11-23</DataFrameRef><DatedVehicleJourneyRef>0108</DatedVehicleJourneyRef></FramedVehicleJourneyRef>
          <PublishedLineName>X46</PublishedLineName>{op}<OriginRef>3290YYA00145</OriginRef>{aimed}
          <VehicleLocation>{lon}{lat}</VehicleLocation>{bearing}<BlockRef>B7</BlockRef>{vehicle}
        </MonitoredVehicleJourney>
        <Extensions><VehicleJourney><Operational><TicketMachine><JourneyCode>9999</JourneyCode></TicketMachine></Operational></VehicleJourney></Extensions>
        </VehicleActivity>
        """;

    [Fact]
    public void Real_captured_response_parses_every_activity()
    {
        using var file = File.OpenRead(Path.Combine(AppContext.BaseDirectory, "Fixtures", "bods-york-real.xml"));

        var d = SiriVmParser.Parse(file);

        Assert.Equal(98, d.Pings.Count + d.Skipped);
        Assert.True(d.Pings.Count > 90);
        Assert.Equal(TimeSpan.FromSeconds(5), d.ShortestPossibleCycle);
        Assert.NotNull(d.ResponseTimestamp);
        Assert.Equal(0, d.TimestampsWithoutOffset);
        Assert.All(d.Pings, p =>
        {
            Assert.InRange(p.Lat, 53.5, 54.5);
            Assert.InRange(p.Lon, -1.8, -0.5);
            Assert.False(string.IsNullOrEmpty(p.Vehicle.Operator));
        });
        Assert.Contains(d.Pings, p => p.OriginAimedDeparture is not null && p.JourneyRef is not null && p.Line is not null);
        Assert.Contains(d.Pings, p => p.Bearing is not null);
    }

    [Fact]
    public void Maps_every_field_and_ignores_namespace_and_extensions()
    {
        var d = ParseText(Delivery(Activity()));

        var p = Assert.Single(d.Pings);
        Assert.Equal(new VehicleId("FYOR", "VEH1"), p.Vehicle);
        Assert.Equal(new DateTimeOffset(2026, 11, 23, 19, 59, 50, TimeSpan.Zero), p.RecordedAt);
        Assert.Equal(53.95, p.Lat);
        Assert.Equal(-1.08, p.Lon);
        Assert.Equal(90, p.Bearing);
        Assert.Equal("X46", p.Line);
        Assert.Equal("X46", p.PublishedLineName);
        Assert.Equal(TravelDirection.Inbound, p.Direction);
        Assert.Equal("3290YYA00145", p.OriginStop);
        Assert.Equal(new DateTimeOffset(2026, 11, 23, 19, 50, 0, TimeSpan.Zero), p.OriginAimedDeparture);
        Assert.Equal("0108", p.JourneyRef);
        Assert.Equal("B7", p.BlockRef);
        Assert.Equal(0, d.Skipped);
        Assert.Equal(new DateTimeOffset(2026, 11, 23, 20, 0, 0, TimeSpan.Zero), d.ResponseTimestamp);
    }

    [Theory]
    [InlineData("op", SiriVmParser.MissingOperator)]
    [InlineData("vehicle", SiriVmParser.MissingVehicle)]
    [InlineData("recorded", SiriVmParser.MissingRecordedAt)]
    [InlineData("lat", SiriVmParser.InvalidPosition)]
    [InlineData("lon", SiriVmParser.InvalidPosition)]
    public void Activities_missing_a_required_field_are_skipped_and_counted(string missing, string reason)
    {
        var activity = missing switch
        {
            "op" => Activity(op: ""),
            "vehicle" => Activity(vehicle: ""),
            "recorded" => Activity(recorded: ""),
            "lat" => Activity(lat: ""),
            _ => Activity(lon: ""),
        };

        var d = ParseText(Delivery(Activity() + activity + Activity(vehicle: "<VehicleRef>VEH2</VehicleRef>")));

        Assert.Equal(2, d.Pings.Count);
        Assert.Equal(1, d.SkippedByReason[reason]);
        Assert.Equal(1, d.Skipped);
    }

    [Theory]
    [InlineData("<Latitude>91</Latitude>", "<Longitude>-1</Longitude>")]
    [InlineData("<Latitude>53</Latitude>", "<Longitude>-181</Longitude>")]
    [InlineData("<Latitude>NaN</Latitude>", "<Longitude>-1</Longitude>")]
    [InlineData("<Latitude>abc</Latitude>", "<Longitude>-1</Longitude>")]
    public void Out_of_range_or_unparseable_coordinates_are_invalid_positions(string lat, string lon)
    {
        var d = ParseText(Delivery(Activity(lat: lat, lon: lon)));

        Assert.Empty(d.Pings);
        Assert.Equal(1, d.SkippedByReason[SiriVmParser.InvalidPosition]);
    }

    [Fact]
    public void Missing_optional_fields_stay_null_and_do_not_skip()
    {
        var d = ParseText(Delivery(Activity(bearing: "", aimed: "")));

        var p = Assert.Single(d.Pings);
        Assert.Null(p.Bearing);
        Assert.Null(p.OriginAimedDeparture);
    }

    [Theory]
    [InlineData("361")]
    [InlineData("-1")]
    [InlineData("north")]
    public void Bearing_outside_0_to_360_becomes_null(string value)
    {
        var d = ParseText(Delivery(Activity(bearing: $"<Bearing>{value}</Bearing>")));

        Assert.Null(Assert.Single(d.Pings).Bearing);
    }

    [Fact]
    public void Timestamps_without_offset_are_treated_as_utc_and_counted()
    {
        var d = ParseText(Delivery(Activity(
            recorded: "<RecordedAtTime>2026-11-23T19:59:50.123456</RecordedAtTime>",
            aimed: "<OriginAimedDepartureTime>2026-11-23T19:50:00</OriginAimedDepartureTime>")));

        var p = Assert.Single(d.Pings);
        Assert.Equal(TimeSpan.Zero, p.RecordedAt.Offset);
        Assert.Equal(19, p.RecordedAt.Hour);
        Assert.Equal(2, d.TimestampsWithoutOffset);
    }

    [Fact]
    public void Timestamps_with_a_non_utc_offset_are_converted_to_utc()
    {
        var d = ParseText(Delivery(Activity(recorded: "<RecordedAtTime>2026-06-23T20:59:50+01:00</RecordedAtTime>")));

        Assert.Equal(new DateTimeOffset(2026, 6, 23, 19, 59, 50, TimeSpan.Zero), Assert.Single(d.Pings).RecordedAt);
        Assert.Equal(0, d.TimestampsWithoutOffset);
    }

    [Fact]
    public void Empty_delivery_yields_no_pings()
    {
        var d = ParseText(Delivery(""));

        Assert.Empty(d.Pings);
        Assert.Equal(0, d.Skipped);
        Assert.Equal(TimeSpan.FromSeconds(5), d.ShortestPossibleCycle);
    }

    [Fact]
    public void Out_of_range_cycle_is_treated_as_missing()
    {
        var d = ParseText(Delivery("", "<ShortestPossibleCycle>P999999999D</ShortestPossibleCycle>"));

        Assert.Null(d.ShortestPossibleCycle);
    }

    [Fact]
    public void Self_closing_activity_is_skipped_without_derailing_the_reader()
    {
        var d = ParseText(Delivery("<VehicleActivity/>" + Activity()));

        Assert.Single(d.Pings);
        Assert.Equal(1, d.Skipped);
    }

    [Fact]
    public void Activities_outside_the_expected_path_are_ignored()
    {
        var xml = "<Siri xmlns=\"http://www.siri.org.uk/siri\"><ServiceDelivery><Other>" + Activity() +
                  "</Other></ServiceDelivery></Siri>";

        Assert.Empty(ParseText(xml).Pings);
    }

    [Fact]
    public void Documents_with_a_dtd_are_rejected()
    {
        var xml = "<!DOCTYPE Siri [<!ENTITY x \"y\">]><Siri xmlns=\"http://www.siri.org.uk/siri\"/>";

        Assert.Throws<XmlException>(() => ParseText(xml));
    }

    [Fact]
    public void Non_siri_documents_and_garbage_throw_xml_exceptions()
    {
        Assert.Throws<XmlException>(() => ParseText("<html><body>Bad gateway</body></html>"));
        Assert.Throws<XmlException>(() => ParseText("not xml at all"));
    }
}
