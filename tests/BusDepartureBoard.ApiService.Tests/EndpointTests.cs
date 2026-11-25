using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

namespace BusDepartureBoard.ApiService.Tests;

/// <summary>The JSON the API sends, field by field: clients depend on these names.</summary>
public class EndpointTests : IClassFixture<EndpointTests.Host>
{
    public sealed class Host : IDisposable
    {
        public ApiFactory Factory { get; } = new ApiFactory().WithFixtures();
        public HttpClient Client { get; }

        public Host() => Client = Factory.CreateClient();

        public void Dispose()
        {
            Client.Dispose();
            Factory.Dispose();
        }
    }

    private readonly HttpClient _client;

    public EndpointTests(Host host) => _client = host.Client;

    private async Task<JsonElement> GetJson(string url)
    {
        var response = await _client.GetAsync(url);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await response.Content.ReadFromJsonAsync<JsonElement>();
    }

    [Fact]
    public async Task Healthz_reports_the_snapshot_the_network_and_the_feed()
    {
        var health = await GetJson("/healthz");

        Assert.Equal(3, health.GetProperty("generation").GetInt32());
        Assert.Equal(7, health.GetProperty("feedLagSeconds").GetDouble());
        Assert.Equal(2, health.GetProperty("vehicles").GetInt32());
        Assert.Equal(0.5, health.GetProperty("matchedRatio").GetDouble());
        Assert.Equal(1, health.GetProperty("liveTrips").GetInt32());
        Assert.Equal(0.5, health.GetProperty("liveShare").GetDouble()); // 3 live of 6 departures on boards
        var byOperator = health.GetProperty("byOperator");
        Assert.Equal(1, byOperator.GetProperty("FYOR").GetProperty("matched").GetInt32());
        Assert.Equal(1, byOperator.GetProperty("FYOR").GetProperty("vehicles").GetInt32());
        Assert.Equal(0, byOperator.GetProperty("EYMS").GetProperty("matched").GetInt32());
        Assert.Equal(1, byOperator.GetProperty("EYMS").GetProperty("vehicles").GetInt32());
        Assert.Equal("test-20261123-abcd1234", health.GetProperty("networkVersion").GetString());
        Assert.Equal("2026-11-23", health.GetProperty("networkServiceDate").GetString());
        Assert.Equal("2026-11-23", health.GetProperty("gtfsFileDate").GetString());
        Assert.Equal(ApiFactory.Now, health.GetProperty("lastTick").GetDateTimeOffset());

        var feed = health.GetProperty("feed");
        foreach (var name in new[] { "lastFetch", "lastSuccess", "lastHttpStatus", "lastError", "consecutiveFailures" })
        {
            Assert.True(feed.TryGetProperty(name, out _), $"feed.{name} is missing");
        }
    }

    [Fact]
    public async Task Stop_search_returns_only_stops_inside_the_scope_box()
    {
        var all = await GetJson("/v1/stops");
        Assert.Equal([Fixtures.Station, Fixtures.Rougier],
            all.EnumerateArray().Select(s => s.GetProperty("atco").GetString()!).Order(StringComparer.Ordinal));

        var byName = await GetJson("/v1/stops?q=rougier");
        var stop = Assert.Single(byName.EnumerateArray());
        Assert.Equal("Rougier Street", stop.GetProperty("name").GetString());
        Assert.Equal(53.9590, stop.GetProperty("lat").GetDouble());
        Assert.Equal(-1.0850, stop.GetProperty("lon").GetDouble());

        // Searching for the out-of-box stop by name or code finds nothing.
        Assert.Empty((await GetJson("/v1/stops?q=leeds")).EnumerateArray());
        Assert.Empty((await GetJson("/v1/stops?q=" + Fixtures.OutOfBox)).EnumerateArray());
    }

    [Fact]
    public async Task Stops_carry_the_naptan_detail_and_the_search_matches_on_it()
    {
        var byIndicator = Assert.Single((await GetJson("/v1/stops?q=stop%20ra")).EnumerateArray());
        Assert.Equal(Fixtures.Rougier, byIndicator.GetProperty("atco").GetString());
        Assert.Equal(
            ("Stop RA", "Rougier Street", "NE", "York"),
            (byIndicator.GetProperty("indicator").GetString(), byIndicator.GetProperty("street").GetString(),
                byIndicator.GetProperty("bearing").GetString(), byIndicator.GetProperty("locality").GetString()));

        var byStreet = Assert.Single((await GetJson("/v1/stops?q=station%20road")).EnumerateArray());
        Assert.Equal(Fixtures.Station, byStreet.GetProperty("atco").GetString());

        // The locality is shared, and one name's stops come out in a steady order: by name, then indicator.
        Assert.Equal([Fixtures.Rougier, Fixtures.Station],
            (await GetJson("/v1/stops?q=york")).EnumerateArray().Select(s => s.GetProperty("atco").GetString()!));
    }

    [Fact]
    public async Task Stop_search_by_position_lists_the_nearest_first()
    {
        var near = await GetJson("/v1/stops?near=53.9581,-1.0929"); // beside the station

        Assert.Equal(Fixtures.Station, near[0].GetProperty("atco").GetString());
    }

    [Fact]
    public async Task Departures_use_the_wire_shape_and_stop_at_the_window()
    {
        var departures = await GetJson($"/v1/stops/{Fixtures.Rougier}/departures");

        var first = Assert.Single(departures.EnumerateArray()); // the 10:20 schedule-only run is outside the 60 minute window
        Assert.Equal("bods:t1", first.GetProperty("tripId").GetString());
        Assert.Equal("FYOR", first.GetProperty("operator").GetProperty("noc").GetString());
        Assert.Equal("First York", first.GetProperty("operator").GetProperty("name").GetString());
        Assert.Equal("6", first.GetProperty("line").GetString());
        Assert.Equal("City Centre", first.GetProperty("destination").GetString());
        Assert.Equal(new DateTimeOffset(2026, 11, 23, 8, 20, 0, TimeSpan.Zero), first.GetProperty("scheduled").GetDateTimeOffset());
        Assert.Equal(new DateTimeOffset(2026, 11, 23, 8, 23, 0, TimeSpan.Zero), first.GetProperty("expected").GetDateTimeOffset());
        Assert.Equal("live", first.GetProperty("source").GetString());
        Assert.Equal(12, first.GetProperty("lastSeenSeconds").GetInt32());
        Assert.Equal(JsonValueKind.Null, first.GetProperty("uncertaintySeconds").ValueKind);

        // The snapshot holds nothing beyond the board horizon, so a wider window is clamped to it, not rejected.
        var wide = await GetJson($"/v1/stops/{Fixtures.Rougier}/departures?window=180");
        Assert.Equal(["live"], wide.EnumerateArray().Select(d => d.GetProperty("source").GetString()!));

        Assert.Empty((await GetJson("/v1/stops/nowhere/departures")).EnumerateArray());
    }

    [Fact]
    public async Task Expected_on_the_wire_is_the_time_the_engine_shows_riders_in_board_order()
    {
        var departures = await GetJson($"/v1/stops/{Fixtures.Station}/departures");

        var shown = departures.EnumerateArray()
            .ToDictionary(d => d.GetProperty("tripId").GetString()!, d => d.GetProperty("expected").GetDateTimeOffset());
        var scheduled = new DateTimeOffset(2026, 11, 23, 8, 20, 0, TimeSpan.Zero);
        Assert.Equal(scheduled, shown["bods:slight"]); // 1 minute late: caught up, so the timetable time
        Assert.Equal(scheduled, shown["bods:edge"]); // exactly the grace, inferred too
        Assert.Equal(scheduled.AddMinutes(-1), shown["bods:early"]); // early stays early
        Assert.Equal(scheduled, shown["bods:booked"]);
        // The engine's order is kept: by the time shown, the early bus first, then the three at 08:20 by trip id.
        Assert.Equal(["bods:early", "bods:booked", "bods:edge", "bods:slight"],
            departures.EnumerateArray().Select(d => d.GetProperty("tripId").GetString()!));
    }

    [Fact]
    public async Task Departures_answer_304_when_the_snapshot_has_not_changed()
    {
        var first = await _client.GetAsync($"/v1/stops/{Fixtures.Rougier}/departures");
        var etag = first.Headers.ETag;
        Assert.NotNull(etag);

        using var again = new HttpRequestMessage(HttpMethod.Get, $"/v1/stops/{Fixtures.Rougier}/departures");
        again.Headers.IfNoneMatch.Add(etag);
        var response = await _client.SendAsync(again);

        Assert.Equal(HttpStatusCode.NotModified, response.StatusCode);
    }

    [Fact]
    public async Task Vehicles_are_a_geojson_feature_collection_that_a_bbox_can_narrow()
    {
        var all = await GetJson("/v1/vehicles");
        Assert.Equal("FeatureCollection", all.GetProperty("type").GetString());
        Assert.Equal(2, all.GetProperty("features").GetArrayLength());

        // west,south,east,north around York only.
        var york = await GetJson("/v1/vehicles?bbox=-1.2,53.9,-0.98,54.02");
        var feature = Assert.Single(york.GetProperty("features").EnumerateArray());
        Assert.Equal("Feature", feature.GetProperty("type").GetString());
        Assert.Equal("Point", feature.GetProperty("geometry").GetProperty("type").GetString());
        var coordinates = feature.GetProperty("geometry").GetProperty("coordinates");
        Assert.Equal(-1.0880, coordinates[0].GetDouble()); // longitude first
        Assert.Equal(53.9585, coordinates[1].GetDouble());

        var properties = feature.GetProperty("properties");
        Assert.Equal("FYOR", properties.GetProperty("operator").GetString());
        Assert.Equal("v1", properties.GetProperty("vehicle").GetString());
        Assert.Equal("6", properties.GetProperty("line").GetString());
        Assert.Equal(90, properties.GetProperty("bearing").GetDouble());
        Assert.Equal("matched", properties.GetProperty("state").GetString());
        Assert.Equal("bods:t1", properties.GetProperty("tripId").GetString());
        Assert.Equal(1234.5, properties.GetProperty("distanceAlong").GetDouble());
        Assert.Equal(95.5, properties.GetProperty("delaySeconds").GetDouble());

        var unmatched = all.GetProperty("features")[1].GetProperty("properties");
        Assert.Equal(JsonValueKind.Null, unmatched.GetProperty("tripId").ValueKind);
        Assert.Equal(JsonValueKind.Null, unmatched.GetProperty("distanceAlong").ValueKind);
        Assert.Equal(JsonValueKind.Null, unmatched.GetProperty("delaySeconds").ValueKind);
    }

    [Fact]
    public async Task The_dev_timetable_lists_a_whole_day_of_boardable_departures()
    {
        var timetable = await GetJson($"/v1/stops/{Fixtures.Rougier}/timetable");

        Assert.Equal("2026-11-23", timetable.GetProperty("date").GetString());
        Assert.Equal(1, timetable.GetProperty("count").GetInt32());
        Assert.Equal("Rougier Street", timetable.GetProperty("stop").GetProperty("name").GetString());

        var row = Assert.Single(timetable.GetProperty("departures").EnumerateArray());
        Assert.Equal("08:20", row.GetProperty("time").GetString());
        Assert.Equal("6", row.GetProperty("line").GetString());
        Assert.Equal("First York", row.GetProperty("operator").GetProperty("name").GetString());
        Assert.Equal("City Centre", row.GetProperty("destination").GetString());
        Assert.Equal("bods:t1", row.GetProperty("tripId").GetString());
        Assert.Equal("2026-11-23", row.GetProperty("serviceDate").GetString());
    }

    [Fact]
    public async Task The_dev_timetable_rejects_stops_outside_the_box_other_dates_and_bad_dates()
    {
        // The network holds the out-of-box origin of the trip, but it has no schedule: not found, not an empty list.
        Assert.Equal(HttpStatusCode.NotFound, (await _client.GetAsync($"/v1/stops/{Fixtures.OutOfBox}/timetable")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await _client.GetAsync("/v1/stops/nowhere/timetable")).StatusCode);

        Assert.Equal(HttpStatusCode.BadRequest,
            (await _client.GetAsync($"/v1/stops/{Fixtures.Rougier}/timetable?date=2026-11-24")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest,
            (await _client.GetAsync($"/v1/stops/{Fixtures.Rougier}/timetable?date=24/11/2026")).StatusCode);
    }
}

public class ProductionEndpointTests
{
    [Fact]
    public async Task The_dev_timetable_is_not_mapped_outside_development()
    {
        using var factory = new ApiFactory("Production").WithFixtures();
        using var client = factory.CreateClient();

        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync($"/v1/stops/{Fixtures.Rougier}/timetable")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/healthz")).StatusCode);
    }

    [Fact]
    public async Task Before_the_first_tick_healthz_has_no_last_tick_and_the_stop_list_is_empty()
    {
        using var factory = new ApiFactory(); // no fixtures published
        using var client = factory.CreateClient();

        var health = await client.GetFromJsonAsync<JsonElement>("/healthz");
        Assert.Equal(0, health.GetProperty("generation").GetInt32());
        Assert.Equal(JsonValueKind.Null, health.GetProperty("lastTick").ValueKind);
        Assert.Equal(JsonValueKind.Null, health.GetProperty("networkVersion").ValueKind);
        Assert.Equal(JsonValueKind.Null, health.GetProperty("matchedRatio").ValueKind);

        var stops = await client.GetFromJsonAsync<JsonElement>("/v1/stops");
        Assert.Empty(stops.EnumerateArray());
    }
}
