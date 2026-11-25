using BusDepartureBoard.Domain;
using BusDepartureBoard.Engine.Prediction;
using BusDepartureBoard.Engine.Tracking;
using BusDepartureBoard.Replay.Block;
using BusDepartureBoard.Replay.Board;
using BusDepartureBoard.Replay.Track;

namespace BusDepartureBoard.Replay.Tests;

public class BoardAuditArgsTests
{
    [Fact]
    public void Archive_zip_date_and_at_least_one_stop_are_required()
    {
        var args = BoardAuditArgs.Parse(
            ["arch", "--stop", "S1", "gtfs.zip", "--date", "2026-11-25", "--stop", "S2", "--out", "o"], out var error);

        Assert.Null(error);
        Assert.NotNull(args);
        Assert.Equal(("arch", "gtfs.zip", new DateOnly(2026, 11, 25), "o", null), (args.ArchiveDir, args.ZipPath, args.Date, args.OutDir, args.ConfigPath));
        Assert.Equal(["S1", "S2"], args.Stops);
    }

    [Theory]
    [InlineData("arch", "gtfs.zip", "--date", "2026-11-25")] // no stop
    [InlineData("arch", "gtfs.zip", "--stop", "S1")] // no date
    public void Missing_arguments_show_the_usage(params string[] args)
    {
        Assert.Null(BoardAuditArgs.Parse(args, out var error));
        Assert.Equal(BoardAuditArgs.Usage, error);
    }

    [Fact]
    public void An_option_without_a_value_is_rejected()
    {
        Assert.Null(BoardAuditArgs.Parse(["arch", "gtfs.zip", "--date", "2026-11-25", "--stop"], out var error));
        Assert.Contains("--stop", error);
    }
}

/// <summary>
/// <c>board-audit</c> and <c>block-audit</c> over a small fixture: trip A runs east S0..S3 from 08:00 (1000 m a minute) and its
/// block continues with trip B, the road back west R0..R3, scheduled from 08:05. Everything runs in UTC.
/// </summary>
public class BoardAuditTests
{
    private static readonly DateOnly Day = new(2026, 11, 25);
    private static readonly DateTimeOffset Eight = new(2026, 11, 25, 8, 0, 0, TimeSpan.Zero);
    private const double MetersPerDegree = 6_371_008.8 * Math.PI / 180.0;

    private static (double Lat, double Lon) At(double east) =>
        (54.0, -1.0 + east / (MetersPerDegree * Math.Cos(54.0 * Math.PI / 180.0)));

    private static Pattern MakePattern(string id, string prefix, bool west)
    {
        var line = (west ? new[] { 3000.0, 2000, 1000, 0 } : new[] { 0.0, 1000, 2000, 3000 }).Select(At).ToArray();
        var cumulative = Polylines.CumulativeMeters(line);
        return new Pattern(
            id, Enumerable.Range(0, 4).Select(i => prefix + i).ToArray(), line, Polylines.StopDistances(line, cumulative, line), cumulative);
    }

    private static Trip MakeTrip(string id, Pattern pattern, int departs, string line) => new(
        id, "FYOR", line, null, "End", null, null, pattern.Id, Day,
        pattern.StopAtcoCodes.Select((code, i) => new TripStopTime(code, departs + 60 * i, departs + 60 * i, true, CanBoard: i < 3)).ToArray());

    private static Network FixtureNetwork()
    {
        var east = MakePattern("east", "S", west: false);
        var back = MakePattern("west", "R", west: true);
        var a = MakeTrip("A", east, 8 * 3600, "4");
        var b = MakeTrip("B", back, 8 * 3600 + 300, "4");
        var midnight = new DateTimeOffset(2026, 11, 25, 0, 0, 0, TimeSpan.Zero);
        var trips = new[] { a, b };
        var stops = new Dictionary<string, Stop>();
        foreach (var (pattern, trip) in new[] { (east, a), (back, b) })
        {
            for (var i = 0; i < 4; i++)
            {
                var point = Polylines.PointAt(pattern.Polyline, pattern.Cumulative, pattern.StopDistances[i]);
                stops[pattern.StopAtcoCodes[i]] = new Stop(pattern.StopAtcoCodes[i], "Stop", point.Lat, point.Lon);
            }
        }

        return new Network
        {
            Version = "test",
            ServiceDate = Day,
            Stops = stops,
            ScopeStops = stops.Keys.ToHashSet(),
            Patterns = new Dictionary<string, Pattern> { ["east"] = east, ["west"] = back },
            Trips = trips.ToDictionary(t => new TripRef(t.TripId, Day)),
            ScheduleByStop = trips
                .SelectMany(t => t.StopTimes.Select((st, i) => (t, i, st)).Where(x => x.st.CanBoard))
                .GroupBy(x => x.st.StopAtcoCode)
                .ToDictionary(g => g.Key, g => g.Select(x => new ScheduledDeparture(x.t, x.i, midnight.AddSeconds(x.st.DepartureSeconds))).OrderBy(d => d.At).ToArray()),
            TripsByOrigin = new Dictionary<OriginKey, IReadOnlyList<TripRef>>
            {
                [new OriginKey("FYOR", "4", "S0", Eight)] = [new TripRef("A", Day)],
                [new OriginKey("FYOR", "4", "R0", Eight.AddMinutes(5))] = [new TripRef("B", Day)],
            },
            NextInBlock = new Dictionary<TripRef, TripRef> { [new TripRef("A", Day)] = new TripRef("B", Day) },
        };
    }

    private static PingBatch Batch(DateTimeOffset at, double east, bool trip2 = false)
    {
        var (lat, lon) = At(east);
        var ping = new VehiclePing(
            new VehicleId("FYOR", "V1"), at, lat, lon, trip2 ? 270 : 90, "4", null, null, trip2 ? "R0" : "S0",
            trip2 ? Eight.AddMinutes(5) : Eight, null, null);
        return new PingBatch(at, [ping]);
    }

    private static PingBatch[] OneTripPast(string _ = "") =>
    [
        Batch(Eight.AddSeconds(30), 500),
        Batch(Eight.AddSeconds(60), 1000),
        Batch(Eight.AddSeconds(90), 1500),
        Batch(Eight.AddSeconds(120), 2000),
        Batch(Eight.AddSeconds(150), 2500),
    ];

    /// <summary>A, four minutes late at the terminus, a wait, the key switching to B and B moving off.</summary>
    private static PingBatch[] LateArrivalThenSwitch() =>
    [
        Batch(Eight.AddMinutes(4), 0),
        Batch(Eight.AddMinutes(5), 1000),
        Batch(Eight.AddMinutes(6), 2000),
        Batch(Eight.AddMinutes(7), 3000), // arrives
        Batch(Eight.AddMinutes(7).AddSeconds(30), 3000), // waits: B shows as inferred
        Batch(Eight.AddMinutes(8), 3000, trip2: true), // the key switches to B
        Batch(Eight.AddMinutes(9).AddSeconds(30), 2800, trip2: true), // B moves off
    ];

    private static BoardAuditResult Audit(PingBatch[] batches, params string[] stops) => BoardAudit.Replay(
        batches, FixtureNetwork(), TimeZoneInfo.Utc, new TrackingOptions(), new PredictionOptions(), stops);

    [Fact]
    public void A_trip_that_passes_a_stop_reports_one_live_trip_no_lingering_and_the_error_of_its_last_eta()
    {
        var result = Audit(OneTripPast(), "S2");

        var summary = StopSummary.From(result.Stops["S2"]);

        Assert.Equal((1, 1, 1), (summary.Departures, summary.LiveDepartures, summary.Passages));
        Assert.Equal(0, summary.LingeringObservations);
        Assert.Equal(0, summary.ExpectedBeforeTick);
        Assert.Equal(0, summary.Jumps);
        Assert.True(summary.MedianAbsErrorSeconds < 1, $"{summary.MedianAbsErrorSeconds}");
    }

    [Fact]
    public void The_report_prints_the_stop_and_passes_when_nothing_failed()
    {
        var result = Audit(OneTripPast(), "S2");
        var output = new StringWriter();

        BoardAuditReport.Write(output, result);

        Assert.Contains("departures seen        1, live 1", output.ToString());
        Assert.Contains("Checked criteria: pass", output.ToString());
    }

    [Fact]
    public void A_late_arrival_a_wait_and_then_the_key_switching_to_the_next_trip_is_one_confirmed_inference()
    {
        var result = Audit(LateArrivalThenSwitch(), "R0");

        var totals = result.ByOperator["FYOR"];
        Assert.Equal((1, 1), (totals.InferredTrips, totals.InferenceConfirmed));
        var summary = StopSummary.From(result.Stops["R0"]);
        Assert.Equal(1, summary.InferredDepartures);
        Assert.Equal(0, summary.EarlyMisses);
        Assert.Equal(0, summary.LingeringObservations);
    }

    [Fact]
    public void The_countdown_page_is_self_contained_and_names_the_stop()
    {
        var result = Audit(OneTripPast(), "S2");

        var page = BoardAuditPage.Render(result.Stops["S2"], "Rougier Street");

        Assert.Contains("Rougier Street S2", page);
        Assert.Contains("<canvas", page);
        Assert.DoesNotContain("</script></script>", page);
        Assert.Equal("board-S2.html", BoardAuditPage.FileName("S2"));
    }

    [Fact]
    public void Block_audit_reports_the_switch_as_during_the_wait_the_next_trip_of_the_block_and_the_turnaround()
    {
        var network = FixtureNetwork();
        var track = TrackAudit.Replay(LateArrivalThenSwitch(), network, TimeZoneInfo.Utc, new TrackingOptions());

        var result = BlockAudit.Analyse(track, network, new TrackingOptions(), new PredictionOptions());

        var change = Assert.Single(result.Switches);
        Assert.Equal((SwitchTiming.WhileWaiting, true, true), (change.Timing, change.IsNextInBlock, change.SameTerminus));
        Assert.Equal(TimeSpan.FromSeconds(150), change.Turnaround); // reached the last stop 08:07, off the origin 08:09:30
        var output = new StringWriter();
        BlockAudit.Write(output, result);
        Assert.Contains("next trip in block    100.0%", output.ToString());
    }
}

/// <summary><see cref="StopSummary"/> over hand-made records.</summary>
public class StopSummaryTests
{
    private static readonly DateTimeOffset Eight = new(2026, 11, 25, 8, 0, 0, TimeSpan.Zero);

    [Fact]
    public void A_later_call_of_a_route_serving_the_stop_twice_is_not_lingering_after_the_first_calls_passage()
    {
        var record = new StopBoardRecord("X");
        for (var tick = 0; tick < 3; tick++)
        {
            var at = Eight.AddMinutes(tick);
            if (tick < 1)
            {
                record.Observations.Add(new BoardObservation(tick, at, "T", Eight.AddMinutes(1), Eight.AddMinutes(1), EtaSource.Live, 0));
            }

            record.Observations.Add(new BoardObservation(tick, at, "T", Eight.AddMinutes(20), Eight.AddMinutes(20), EtaSource.Live, 12));
        }

        record.Passages.Add(new BoardPassage("T", Eight.AddMinutes(1), Eight.AddMinutes(1), 1, 0));

        var summary = StopSummary.From(record);

        Assert.Equal(0, summary.LingeringObservations);
        Assert.Equal(0, summary.Jumps); // the two calls are 19 minutes apart, not a jump
    }

    [Fact]
    public void The_passed_call_still_on_the_board_after_its_passage_is_lingering()
    {
        var record = new StopBoardRecord("X");
        record.Observations.Add(new BoardObservation(0, Eight, "T", Eight.AddMinutes(1), Eight.AddMinutes(1), EtaSource.Live, 0));
        record.Observations.Add(new BoardObservation(2, Eight.AddMinutes(2), "T", Eight.AddMinutes(1), Eight.AddMinutes(2), EtaSource.Schedule, 0));
        record.Passages.Add(new BoardPassage("T", Eight.AddMinutes(1), Eight.AddMinutes(1), 1, 0));

        Assert.Equal(1, StopSummary.From(record).LingeringObservations);
    }
}
