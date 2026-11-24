using System.Globalization;
using System.Text;
using BusDepartureBoard.Domain;
using Sylvan.Data.Csv;

namespace BusDepartureBoard.Bods.Naptan;

/// <summary>What NaPTAN adds to a GTFS stop. Each field is null when NaPTAN left it blank or put a placeholder.</summary>
public sealed record NaptanStop(string? Indicator, string? Street, string? Bearing, string? Locality);

/// <summary>Reads a NaPTAN stops CSV (one ATCO area's <c>Stops.csv</c>) and applies it to a network.</summary>
public static class NaptanStops
{
    /// <summary>
    /// ATCO code to detail for every active stop in the file. Columns are found by header name, and a file without an
    /// <c>ATCOCode</c> column is rejected so a broken download is never taken for data.
    /// </summary>
    public static Dictionary<string, NaptanStop> Read(Stream csv)
    {
        using var reader = new StreamReader(csv, new UTF8Encoding(false), detectEncodingFromByteOrderMarks: true);
        using var table = CsvDataReader.Create(reader, new CsvDataReaderOptions
        {
            HasHeaders = true,
            Culture = CultureInfo.InvariantCulture,
        });

        var columns = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < table.FieldCount; i++)
        {
            columns[table.GetName(i).Trim()] = i;
        }

        if (!columns.TryGetValue("ATCOCode", out var atco))
        {
            throw new InvalidDataException("The NaPTAN file has no ATCOCode column.");
        }

        int Col(string name) => columns.GetValueOrDefault(name, -1);
        var (indicator, street, bearing, locality, status) = (Col("Indicator"), Col("Street"), Col("Bearing"), Col("LocalityName"), Col("Status"));

        string? Text(int column) => column < 0 ? null : Clean(table.GetString(column));

        var stops = new Dictionary<string, NaptanStop>(StringComparer.Ordinal);
        while (table.Read())
        {
            var code = Text(atco);
            if (code is null || Text(status) is { } s && !s.Equals("active", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            stops[code] = new NaptanStop(Text(indicator), Text(street), Text(bearing), Text(locality));
        }

        return stops;
    }

    /// <summary>Trimmed text, or null for blank and NaPTAN's placeholders ("N/A", "-").</summary>
    internal static string? Clean(string? text)
    {
        var trimmed = text?.Trim();
        return string.IsNullOrEmpty(trimmed) || trimmed is "N/A" or "n/a" or "-" ? null : trimmed;
    }

    /// <summary>The first three characters of an ATCO code are its area; the digits-only ones are real areas.</summary>
    public static IReadOnlyList<string> AreaCodes(IEnumerable<string> atcoCodes) =>
        atcoCodes
            .Where(c => c.Length >= 3 && char.IsAsciiDigit(c[0]) && char.IsAsciiDigit(c[1]) && char.IsAsciiDigit(c[2]))
            .Select(c => c[..3])
            .Distinct(StringComparer.Ordinal)
            .Order(StringComparer.Ordinal)
            .ToList();

    /// <summary>
    /// The network with NaPTAN's indicator, street, bearing and locality on every stop it knows. Stops it does not know keep
    /// what the GTFS gave. Returns the network itself when there is nothing to add.
    /// </summary>
    public static Network Apply(Network network, IReadOnlyDictionary<string, NaptanStop> naptan)
    {
        if (naptan.Count == 0 || network.Stops.Count == 0)
        {
            return network;
        }

        var stops = new Dictionary<string, Stop>(network.Stops.Count, StringComparer.Ordinal);
        foreach (var (id, stop) in network.Stops)
        {
            stops[id] = naptan.TryGetValue(id, out var extra)
                ? stop with { Indicator = extra.Indicator, Street = extra.Street, Bearing = extra.Bearing, Locality = extra.Locality }
                : stop;
        }

        return network.WithStops(stops);
    }
}
