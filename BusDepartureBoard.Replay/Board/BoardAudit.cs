using System.Globalization;
using System.Text.Json;
using BusDepartureBoard.Bods.Gtfs;
using BusDepartureBoard.Bods.Siri;
using BusDepartureBoard.Domain;
using BusDepartureBoard.Engine;
using BusDepartureBoard.Engine.Prediction;
using BusDepartureBoard.Engine.Tracking;
using BusDepartureBoard.Storage;
using Microsoft.Extensions.Logging.Abstractions;

namespace BusDepartureBoard.Replay.Board;

/// <summary>
/// <c>board-audit</c>: the Block 5 done check. Runs the same engine as <c>track-audit</c>, records the chosen stops' boards
/// after every tick together with the passages the tick reported, and reports per stop how the live departures behaved:
/// jumps, lingering after the passage, the error of the last ETA, and how the next-trip inferences fared. Also writes one
/// countdown page per stop.
/// </summary>
internal static class BoardAudit
{
    public static async Task<int> RunAsync(string[] args)
    {
        var options = BoardAuditArgs.Parse(args, out var error);
        if (options is null)
        {
            Console.Error.WriteLine(error);
            return 2;
        }

        var config = ScopeConfig.Load(options.ConfigPath);
        Console.WriteLine($"Loading {options.ZipPath} for {options.Date:yyyy-MM-dd} ...");
        var network = GtfsNetworkLoader.Load(options.ZipPath, options.Date, config.Scope, config.Zone, NullLogger.Instance);
        Console.WriteLine($"Network {network.Version}: {network.Trips.Count} trips.");

        var archive = new GzipRawArchive(Microsoft.Extensions.Options.Options.Create(new ArchiveOptions { Directory = options.ArchiveDir }));
        var (from, to) = ServiceTime.ClockDay(options.Date, config.Zone);
        var batches = new List<PingBatch?>();
        await foreach (var (fetchedAt, body) in archive.ReadAsync(from, to).ConfigureAwait(false))
        {
            try
            {
                using var stream = new MemoryStream(body, writable: false);
                batches.Add(new PingBatch(fetchedAt, SiriVmParser.Parse(stream).Pings));
            }
            catch (System.Xml.XmlException)
            {
                batches.Add(null);
            }
        }

        var result = Replay(batches, network, config.Zone, config.Tracking, config.Prediction, options.Stops);
        if (result.Ticks == 0)
        {
            Console.Error.WriteLine("No archived responses found for that date.");
            return 1;
        }

        Console.WriteLine($"{result.Ticks} responses replayed ({result.UnreadableResponses} unreadable).\n");
        BoardAuditReport.Write(Console.Out, result);

        Directory.CreateDirectory(options.OutDir);
        foreach (var record in result.Stops.Values)
        {
            var path = Path.Combine(options.OutDir, BoardAuditPage.FileName(record.Atco));
            await File.WriteAllTextAsync(path, BoardAuditPage.Render(record, network.Stops.GetValueOrDefault(record.Atco)?.Name)).ConfigureAwait(false);
            Console.WriteLine($"Countdown: {Path.GetFullPath(path)}");
        }

        return 0;
    }

    /// <summary>One engine over the batches in order; <c>now</c> is each batch's fetch time. A null batch is an unreadable response.</summary>
    internal static BoardAuditResult Replay(
        IEnumerable<PingBatch?> batches, Network network, TimeZoneInfo zone, TrackingOptions tracking,
        PredictionOptions prediction, IReadOnlyCollection<string> stops)
    {
        var result = new BoardAuditResult();
        foreach (var stop in stops)
        {
            result.Stops[stop] = new StopBoardRecord(stop);
        }

        var engine = new Engine.Engine(
            network, new LineOriginTimeMatcher(tracking), new ScheduleDelayPredictor(zone, prediction), tracking, zone, prediction);
        foreach (var batch in batches)
        {
            if (batch is null)
            {
                result.UnreadableResponses++;
                continue;
            }

            var tick = engine.Apply(batch, batch.FetchedAt);
            var index = result.Ticks++;
            foreach (var (op, stats) in tick.Stats.ByOperator)
            {
                if (!result.ByOperator.TryGetValue(op, out var total))
                {
                    result.ByOperator[op] = total = new OperatorStats();
                }

                total.Add(stats);
            }

            foreach (var record in result.Stops.Values)
            {
                if (tick.Snapshot.DeparturesByStop.TryGetValue(record.Atco, out var board))
                {
                    record.Observations.AddRange(board.Select(d =>
                        new BoardObservation(index, batch.FetchedAt, d.TripId, d.Scheduled, d.Expected, d.Source, d.StopIndex)));
                }

                record.Passages.AddRange(tick.Passages
                    .Where(p => p.StopAtcoCode == record.Atco)
                    .Select(p => new BoardPassage(p.Trip.TripId, p.PassedAt, batch.FetchedAt, index, p.StopIndex)));
            }
        }

        return result;
    }
}

/// <summary>Prints the per-stop and per-operator numbers of a <see cref="BoardAuditResult"/>, with the pass criteria it can check.</summary>
internal static class BoardAuditReport
{
    public static void Write(TextWriter output, BoardAuditResult result)
    {
        var failures = new List<string>();
        foreach (var (atco, record) in result.Stops.OrderBy(kv => kv.Key, StringComparer.Ordinal))
        {
            var s = StopSummary.From(record);
            output.WriteLine(atco);
            output.WriteLine($"  departures seen        {s.Departures}, live {s.LiveDepartures} ({Pct(s.LiveDepartures, s.Departures)}), inferred {s.InferredDepartures}");
            output.WriteLine($"  live jumps             largest {Num(s.MaxJumpSeconds)} s, over 2 min: {s.Jumps}");
            output.WriteLine($"  expected before tick   {s.ExpectedBeforeTick}");
            output.WriteLine($"  on board after passage {s.LingeringObservations} ticks after the one that reported it, up to {Num(s.MaxLingerSeconds)} s after the passage time ({s.Passages} passages)");
            output.WriteLine($"  last ETA error (median) at passage {Num(s.MedianAbsErrorSeconds)} s, 5 min before {Num(s.MedianAbsError5Seconds)} s, 10 min before {Num(s.MedianAbsError10Seconds)} s");
            output.WriteLine($"  inferred, then passed  {s.InferredPassed}, early misses {s.EarlyMisses}");
            output.WriteLine();

            if (s.LingeringObservations > 0)
            {
                failures.Add($"{atco}: a trip stayed on the board after its passage was reported");
            }

            if (s.ExpectedBeforeTick > 0)
            {
                failures.Add($"{atco}: a live expected time was earlier than its tick");
            }

            if (s.MedianAbsErrorSeconds is > 60)
            {
                failures.Add($"{atco}: median error of the last ETA is over a minute");
            }

            if (s.InferredPassed > 0 && s.EarlyMisses > 0.02 * s.InferredPassed)
            {
                failures.Add($"{atco}: more than 2% of inferred trips left earlier than shown");
            }
        }

        foreach (var (op, t) in result.ByOperator.OrderBy(kv => kv.Key, StringComparer.Ordinal))
        {
            output.WriteLine(op);
            output.WriteLine($"  inferences             started {t.InferredTrips}: confirmed {t.InferenceConfirmed}, route change {t.InferenceRouteChange}, depot {t.InferenceDepot}, taken {t.InferenceTaken}, expired {t.InferenceExpired}, lost {t.InferenceLost}");
            output.WriteLine($"  implausible delays     {t.ImplausibleDelays}");
            output.WriteLine();
            var ended = t.InferenceConfirmed + t.InferenceRouteChange + t.InferenceDepot + t.InferenceTaken + t.InferenceExpired + t.InferenceLost;
            if (ended >= 10 && t.InferenceConfirmed < 0.9 * ended)
            {
                failures.Add($"{op}: inference confirmed for under 90% of {ended} trips (switch it off in InferNextTripOperators)");
            }
        }

        output.WriteLine(failures.Count == 0
            ? "Checked criteria: pass. (Jumps need explaining by eye; ETA order along a trip is not measured here.)"
            : "Checked criteria failed:\n  " + string.Join("\n  ", failures));
    }

    private static string Pct(int part, int whole) =>
        whole == 0 ? "-" : (100.0 * part / whole).ToString("0.0", CultureInfo.InvariantCulture) + "%";

    private static string Num(double? value) =>
        value is { } v ? v.ToString("0.0", CultureInfo.InvariantCulture) : "-";
}

/// <summary>One self-contained page per stop: a countdown line per trip, minutes until expected against wall-clock time.</summary>
internal static class BoardAuditPage
{
    public static string FileName(string atco) =>
        "board-" + string.Concat(atco.Select(c => char.IsLetterOrDigit(c) || c is '-' or '_' ? c : '_')) + ".html";

    public static string Render(StopBoardRecord record, string? name)
    {
        var data = new
        {
            stop = (name is null ? "" : name + " ") + record.Atco,
            trips = record.Observations.GroupBy(o => o.TripId).Select(g => new
            {
                id = g.Key,
                points = g.OrderBy(o => o.Tick).Select(o => new object[]
                {
                    o.At.ToUnixTimeSeconds(),
                    Math.Round((o.Expected - o.At).TotalMinutes, 2),
                    o.Source.ToString().ToLowerInvariant(),
                }).ToList(),
                passed = record.Passages.Where(p => p.TripId == g.Key).Select(p => p.PassedAt.ToUnixTimeSeconds()).ToList(),
            }).ToList(),
        };
        var json = JsonSerializer.Serialize(data).Replace("</", "<\\/");
        return $$"""
            <!doctype html><meta charset="utf-8"><title>Board {{System.Net.WebUtility.HtmlEncode(record.Atco)}}</title>
            <body style="font:14px sans-serif;margin:16px"><h1 id="t"></h1>
            <p>Minutes until expected, against time. A perfect prediction is a straight 45° line reaching zero at the passage (dot).
            Solid: live. Dashed: scheduled. Dotted: inferred.</p>
            <canvas id="c" width="1100" height="520" style="border:1px solid #ccc"></canvas>
            <script>
            const d = {{json}};
            document.getElementById('t').textContent = d.stop;
            const c = document.getElementById('c'), g = c.getContext('2d'), W = c.width, H = c.height, m = 50;
            const ts = d.trips.flatMap(t => t.points.map(p => p[0])), t0 = Math.min(...ts), t1 = Math.max(...ts);
            const ys = d.trips.flatMap(t => t.points.map(p => p[1])), ymax = Math.max(1, ...ys);
            const x = t => m + (t - t0) / Math.max(1, t1 - t0) * (W - 2 * m), y = v => H - m - v / ymax * (H - 2 * m);
            g.strokeStyle = '#999'; g.beginPath(); g.moveTo(m, m); g.lineTo(m, H - m); g.lineTo(W - m, H - m); g.stroke();
            g.fillText(ymax.toFixed(0) + ' min', 4, m); g.fillText('0', 30, H - m);
            g.fillText(new Date(t0 * 1000).toISOString().slice(11, 19) + ' UTC', m, H - 20);
            g.fillText(new Date(t1 * 1000).toISOString().slice(11, 19) + ' UTC', W - m - 60, H - 20);
            d.trips.forEach((t, i) => {
              const hue = (i * 47) % 360; g.strokeStyle = g.fillStyle = `hsl(${hue},70%,40%)`;
              let prev = null;
              t.points.forEach(p => {
                if (prev) { g.setLineDash(p[2] === 'live' ? [] : p[2] === 'inferred' ? [2, 3] : [6, 4]);
                  g.beginPath(); g.moveTo(x(prev[0]), y(prev[1])); g.lineTo(x(p[0]), y(p[1])); g.stroke(); }
                prev = p;
              });
              g.setLineDash([]); t.passed.forEach(p => { g.beginPath(); g.arc(x(p), y(0), 4, 0, 7); g.fill(); });
            });
            </script>
            """;
    }
}
