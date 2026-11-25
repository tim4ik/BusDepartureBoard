using System.Text.Json;
using BusDepartureBoard.Domain;
using BusDepartureBoard.Engine.Tracking;

namespace BusDepartureBoard.Replay.Track;

/// <summary>
/// One self-contained HTML page per vehicle: a Leaflet map (the library and tiles load from the web) with the pattern, the
/// raw pings coloured by time and the snapped point at d for each ping, and a canvas chart of d against time. The pass
/// criteria are visual: snapped points follow the bus along the right road, and d rises as a staircase, flat at stops.
/// </summary>
internal static class TrackAuditMap
{
    public static string FileName(VehicleId vehicle) =>
        "track-" + Sanitise(vehicle.Operator) + "-" + Sanitise(vehicle.VehicleRef) + ".html";

    private static string Sanitise(string text) =>
        string.Concat(text.Select(c => char.IsLetterOrDigit(c) || c is '-' or '_' ? c : '_'));

    /// <summary>
    /// The page for <paramref name="steps"/>, showing the longest run: a seed and the pings tracked after it. Every match
    /// (a new trip, or the same trip again after the track was lost) restarts d, so mixing runs would draw a step back
    /// that the tracker never made.
    /// </summary>
    public static string Render(VehicleId vehicle, IReadOnlyList<AuditStep> steps)
    {
        var onPattern = LongestRun(steps);
        var pattern = onPattern[0].Pattern;

        var data = new
        {
            vehicle = $"{vehicle.Operator}:{vehicle.VehicleRef}",
            trips = onPattern.Select(s => s.Trip.TripId).Distinct().ToList(),
            pattern = pattern.Polyline.Select(p => new[] { p.Lat, p.Lon }).ToList(),
            stops = pattern.StopDistances,
            steps = onPattern.Select(s =>
            {
                var snapped = Polylines.PointAt(pattern.Polyline, pattern.Cumulative, s.DistanceAlongMeters);
                return new
                {
                    t = s.At.ToUnixTimeMilliseconds(),
                    lat = s.Lat,
                    lon = s.Lon,
                    sLat = snapped.Lat,
                    sLon = snapped.Lon,
                    d = Math.Round(s.DistanceAlongMeters, 1),
                    raw = double.IsNaN(s.RawAlongMeters) ? (double?)null : Math.Round(s.RawAlongMeters, 1),
                    offset = double.IsNaN(s.OffsetMeters) ? (double?)null : Math.Round(s.OffsetMeters, 1),
                    kind = s.Kind.ToString(),
                };
            }).ToList(),
        };

        return Template.Replace("__TITLE__", System.Net.WebUtility.HtmlEncode(data.vehicle))
            .Replace("__DATA__", JsonSerializer.Serialize(data));
    }

    internal static List<AuditStep> LongestRun(IReadOnlyList<AuditStep> steps)
    {
        List<AuditStep> best = [], current = [];
        foreach (var step in steps)
        {
            if (step.Kind == ProgressKind.Seeded && current.Count > 0)
            {
                best = current.Count > best.Count ? current : best;
                current = [];
            }

            current.Add(step);
        }

        return current.Count > best.Count ? current : best;
    }

    // JsonSerializer's default encoder escapes < > & ', so the data cannot close the script element.
    private const string Template = """
        <!DOCTYPE html>
        <html lang="en">
        <head>
        <meta charset="utf-8">
        <title>Track __TITLE__</title>
        <link rel="stylesheet" href="https://unpkg.com/leaflet@1.9.4/dist/leaflet.css">
        <script src="https://unpkg.com/leaflet@1.9.4/dist/leaflet.js"></script>
        <style>
          body { margin: 0; font: 14px system-ui, sans-serif; }
          header { padding: 8px 12px; }
          #map { height: 62vh; }
          #chart { width: 100%; height: 30vh; display: block; }
          .key span { display: inline-block; width: 10px; height: 10px; border-radius: 50%; margin: 0 4px 0 12px; }
        </style>
        </head>
        <body>
        <header>
          <strong id="title"></strong>
          <span class="key"><span style="background:hsl(240,80%,50%)"></span>early ping
            <span style="background:hsl(0,80%,50%)"></span>late ping
            <span style="background:#000"></span>snapped point at d</span>
        </header>
        <div id="map"></div>
        <canvas id="chart"></canvas>
        <script>
        const data = __DATA__;
        document.getElementById('title').textContent =
          data.vehicle + ' - ' + data.steps.length + ' pings on ' + data.trips.join(', ');

        const map = L.map('map');
        L.tileLayer('https://tile.openstreetmap.org/{z}/{x}/{y}.png', { maxZoom: 19, attribution: '&copy; OpenStreetMap' }).addTo(map);
        const line = L.polyline(data.pattern, { color: '#2563eb', weight: 4, opacity: 0.6 }).addTo(map);
        map.fitBounds(line.getBounds());

        const t0 = data.steps[0].t, t1 = data.steps[data.steps.length - 1].t;
        const colour = t => 'hsl(' + (240 * (1 - (t - t0) / Math.max(1, t1 - t0))) + ',80%,50%)';
        for (const s of data.steps) {
          const tip = new Date(s.t).toISOString().substring(11, 19) + ' ' + s.kind + ' d=' + s.d + ' m, offset ' + s.offset + ' m';
          L.polyline([[s.lat, s.lon], [s.sLat, s.sLon]], { color: '#888', weight: 1 }).addTo(map);
          L.circleMarker([s.lat, s.lon], { radius: 5, color: colour(s.t), fillOpacity: 0.9, weight: 1 }).bindTooltip(tip).addTo(map);
          L.circleMarker([s.sLat, s.sLon], { radius: 2, color: '#000', fillOpacity: 1, weight: 1 }).addTo(map);
        }

        // d against time: a rising staircase, flat at stops, never stepping back. Grey rules are the stops; hollow dots are
        // the raw projections, so jitter and ignored backward jumps are visible next to the kept d.
        const canvas = document.getElementById('chart');
        const ratio = window.devicePixelRatio || 1;
        canvas.width = canvas.clientWidth * ratio; canvas.height = canvas.clientHeight * ratio;
        const g = canvas.getContext('2d'); g.scale(ratio, ratio);
        const w = canvas.clientWidth, h = canvas.clientHeight, pad = 40;
        const end = Math.max(...data.stops, ...data.steps.map(s => s.d));
        const x = t => pad + (t - t0) / Math.max(1, t1 - t0) * (w - pad - 10);
        const y = d => h - 20 - d / Math.max(1, end) * (h - 30);
        g.strokeStyle = '#ddd'; g.lineWidth = 1;
        for (const d of data.stops) { g.beginPath(); g.moveTo(pad, y(d)); g.lineTo(w - 10, y(d)); g.stroke(); }
        g.strokeStyle = '#000'; g.lineWidth = 2; g.beginPath();
        data.steps.forEach((s, i) => i ? g.lineTo(x(s.t), y(s.d)) : g.moveTo(x(s.t), y(s.d)));
        g.stroke();
        g.strokeStyle = '#d33'; g.lineWidth = 1;
        for (const s of data.steps) {
          if (s.raw !== null) { g.beginPath(); g.arc(x(s.t), y(s.raw), 2.5, 0, 7); g.stroke(); }
        }
        g.fillStyle = '#444'; g.font = '11px system-ui';
        g.fillText('d (m)', 4, 12);
        g.fillText(new Date(t0).toISOString().substring(11, 19) + ' UTC', pad, h - 4);
        g.fillText(new Date(t1).toISOString().substring(11, 19), w - 60, h - 4);
        </script>
        </body>
        </html>
        """;
}
