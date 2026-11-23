using System.Globalization;
using System.Xml;
using BusDepartureBoard.Domain;

namespace BusDepartureBoard.Bods;

/// <summary>Result of parsing one SIRI-VM response.</summary>
public sealed record SiriVmDelivery(
    DateTimeOffset? ResponseTimestamp,
    TimeSpan? ShortestPossibleCycle,
    IReadOnlyList<VehiclePing> Pings,
    IReadOnlyDictionary<string, int> SkippedByReason,
    int TimestampsWithoutOffset)
{
    public int Skipped => SkippedByReason.Values.Sum();
}

/// <summary>
/// Streaming <see cref="XmlReader"/> parser for SIRI-VM. Elements are matched by local name (namespace ignored) under
/// <c>Siri/ServiceDelivery/VehicleMonitoringDelivery/VehicleActivity</c>; everything else, including <c>Extensions</c>,
/// is skipped. Reads only: RecordedAtTime, OperatorRef, VehicleRef, LineRef, PublishedLineName, DirectionRef, OriginRef,
/// OriginAimedDepartureTime, FramedVehicleJourneyRef/DatedVehicleJourneyRef (else VehicleJourneyRef), BlockRef,
/// VehicleLocation, Bearing.
/// </summary>
public static class SiriVmParser
{
    public const string MissingOperator = "missing-operator";
    public const string MissingVehicle = "missing-vehicle";
    public const string MissingRecordedAt = "missing-recorded-at";
    public const string InvalidPosition = "invalid-position";

    private const string Mvj = "MonitoredVehicleJourney/";

    public static SiriVmDelivery Parse(Stream xml)
    {
        // DTDs are prohibited and no resolver is set because the body is untrusted input.
        var settings = new XmlReaderSettings
        {
            DtdProcessing = DtdProcessing.Prohibit,
            XmlResolver = null,
            IgnoreWhitespace = true,
            IgnoreComments = true,
            IgnoreProcessingInstructions = true,
        };

        using var reader = XmlReader.Create(xml, settings);
        var pings = new List<VehiclePing>();
        var skipped = new Dictionary<string, int>();
        var counters = new Counters();
        DateTimeOffset? responseTimestamp = null;
        TimeSpan? cycle = null;

        // Names of the open elements, e.g. "Siri/ServiceDelivery/VehicleMonitoringDelivery".
        var path = new List<string>();

        // ReadElementContentAsString already moves past the element, so the next Read must be skipped.
        var skipRead = false;
        string Text()
        {
            skipRead = true;
            return reader.ReadElementContentAsString();
        }

        while (skipRead || reader.Read())
        {
            skipRead = false;
            if (reader.NodeType == XmlNodeType.EndElement)
            {
                path.RemoveAt(path.Count - 1);
                continue;
            }

            if (reader.NodeType != XmlNodeType.Element)
            {
                continue;
            }

            var name = reader.LocalName;
            var parent = string.Join('/', path);
            if (path.Count == 0 && name != "Siri")
            {
                throw new XmlException($"Unexpected document element '{name}'; expected Siri.");
            }

            if (parent == "Siri/ServiceDelivery/VehicleMonitoringDelivery" && name == "VehicleActivity")
            {
                // Disposing the subtree leaves the reader on the VehicleActivity end element, which is not on the path;
                // the next Read moves past it.
                using (var subtree = reader.ReadSubtree())
                {
                    ParseActivity(subtree, pings, skipped, counters);
                }

                continue;
            }

            if (parent == "Siri/ServiceDelivery" && name == "ResponseTimestamp")
            {
                responseTimestamp = ParseTime(Text(), counters);
                continue;
            }

            if (parent == "Siri/ServiceDelivery/VehicleMonitoringDelivery" && name == "ShortestPossibleCycle")
            {
                cycle = ParseDuration(Text());
                continue;
            }

            if (!reader.IsEmptyElement)
            {
                path.Add(name);
            }
        }

        return new SiriVmDelivery(responseTimestamp, cycle, pings, skipped, counters.NoOffset);
    }

    private sealed class Counters
    {
        public int NoOffset;
    }

    private static void ParseActivity(
        XmlReader activity, List<VehiclePing> pings, Dictionary<string, int> skipped, Counters counters)
    {
        string? recordedAt = null, op = null, vehicle = null, line = null, lineName = null, direction = null;
        string? origin = null, originAimed = null, framedJourney = null, journey = null, block = null;
        string? bearing = null, lat = null, lon = null;

        var skipRead = false;
        string Text()
        {
            skipRead = true;
            return activity.ReadElementContentAsString();
        }

        var stack = new List<string>();
        activity.Read(); // onto <VehicleActivity>
        while (skipRead || activity.Read())
        {
            skipRead = false;
            if (activity.NodeType == XmlNodeType.EndElement)
            {
                if (stack.Count > 0)
                {
                    stack.RemoveAt(stack.Count - 1);
                }

                continue;
            }

            if (activity.NodeType != XmlNodeType.Element)
            {
                continue;
            }

            var rel = stack.Count == 0 ? activity.LocalName : string.Join('/', stack) + "/" + activity.LocalName;
            switch (rel)
            {
                case "RecordedAtTime": recordedAt = Text(); continue;
                case Mvj + "OperatorRef": op = Text(); continue;
                case Mvj + "VehicleRef": vehicle = Text(); continue;
                case Mvj + "LineRef": line = Text(); continue;
                case Mvj + "PublishedLineName": lineName = Text(); continue;
                case Mvj + "DirectionRef": direction = Text(); continue;
                case Mvj + "OriginRef": origin = Text(); continue;
                case Mvj + "OriginAimedDepartureTime": originAimed = Text(); continue;
                case Mvj + "FramedVehicleJourneyRef/DatedVehicleJourneyRef":
                    framedJourney = Text();
                    continue;
                case Mvj + "VehicleJourneyRef": journey = Text(); continue;
                case Mvj + "BlockRef": block = Text(); continue;
                case Mvj + "Bearing": bearing = Text(); continue;
                case Mvj + "VehicleLocation/Latitude": lat = Text(); continue;
                case Mvj + "VehicleLocation/Longitude": lon = Text(); continue;
            }

            if (!activity.IsEmptyElement)
            {
                stack.Add(activity.LocalName);
            }
        }

        op = Clean(op);
        vehicle = Clean(vehicle);
        var recorded = ParseTime(recordedAt, counters);

        if (op is null) { Skip(skipped, MissingOperator); return; }
        if (vehicle is null) { Skip(skipped, MissingVehicle); return; }
        if (recorded is null) { Skip(skipped, MissingRecordedAt); return; }
        if (!TryParseCoordinate(lat, 90, out var latitude) || !TryParseCoordinate(lon, 180, out var longitude))
        {
            Skip(skipped, InvalidPosition);
            return;
        }

        double? bearingDeg = double.TryParse(Clean(bearing), NumberStyles.Float, CultureInfo.InvariantCulture, out var b)
            && b is >= 0 and <= 360 ? b : null;

        pings.Add(new VehiclePing(
            new VehicleId(op, vehicle),
            recorded.Value,
            latitude,
            longitude,
            bearingDeg,
            Clean(line),
            Clean(lineName),
            Clean(direction),
            Clean(origin),
            ParseTime(originAimed, counters),
            Clean(framedJourney) ?? Clean(journey),
            Clean(block)));
    }

    private static void Skip(Dictionary<string, int> skipped, string reason) =>
        skipped[reason] = skipped.GetValueOrDefault(reason) + 1;

    private static string? Clean(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();

    private static bool TryParseCoordinate(string? s, double limit, out double value) =>
        double.TryParse(Clean(s), NumberStyles.Float, CultureInfo.InvariantCulture, out value)
        && double.IsFinite(value) && Math.Abs(value) <= limit;

    /// <summary>Timestamps without a UTC offset are treated as UTC and counted, so the assumption stays visible.</summary>
    private static DateTimeOffset? ParseTime(string? s, Counters counters)
    {
        s = Clean(s);
        if (s is null)
        {
            return null;
        }

        if (!DateTimeOffset.TryParse(s, CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var t))
        {
            return null;
        }

        if (!HasOffset(s))
        {
            counters.NoOffset++;
        }

        return t;
    }

    private static bool HasOffset(string s)
    {
        if (s.EndsWith('Z') || s.EndsWith('z'))
        {
            return true;
        }

        // The date part has dashes of its own, so only look after the 'T'.
        var t = s.IndexOf('T');
        return t >= 0 && s.AsSpan(t).IndexOfAny('+', '-') >= 0;
    }

    private static TimeSpan? ParseDuration(string? s)
    {
        try
        {
            return Clean(s) is { } v ? XmlConvert.ToTimeSpan(v) : null;
        }
        catch (Exception ex) when (ex is FormatException or OverflowException)
        {
            return null;
        }
    }
}
