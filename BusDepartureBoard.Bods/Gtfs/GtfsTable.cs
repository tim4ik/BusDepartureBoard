using System.Globalization;
using System.IO.Compression;
using System.Text;
using Sylvan.Data.Csv;

namespace BusDepartureBoard.Bods.Gtfs;

/// <summary>
/// One CSV file read straight out of the zip. Columns are found by header name (a BOM or stray spaces in the header are
/// ignored) and a missing column reads as empty, so optional GTFS columns need no special cases.
/// </summary>
internal sealed class GtfsTable : IDisposable
{
    private const int CancelCheckEvery = 1 << 16;

    private readonly CsvDataReader _csv;
    private int _rowCount;
    private readonly Dictionary<string, int> _columns = new(StringComparer.OrdinalIgnoreCase);

    private GtfsTable(CsvDataReader csv)
    {
        _csv = csv;
        for (var i = 0; i < csv.FieldCount; i++)
        {
            _columns[csv.GetName(i).Trim().TrimStart('﻿').Trim()] = i;
        }
    }

    /// <summary>Opens <paramref name="fileName"/>, or returns null when the zip has no such entry.</summary>
    public static GtfsTable? Open(ZipArchive zip, string fileName)
    {
        var entry = zip.GetEntry(fileName);
        if (entry is null)
        {
            return null;
        }

        // StreamReader consumes a UTF-8 BOM if there is one.
        var reader = new StreamReader(entry.Open(), new UTF8Encoding(false), detectEncodingFromByteOrderMarks: true,
            bufferSize: 1 << 16);
        try
        {
            var csv = CsvDataReader.Create(reader, new CsvDataReaderOptions
            {
                HasHeaders = true,
                Culture = CultureInfo.InvariantCulture,
                BufferSize = 1 << 18,
                OwnsReader = true,
            });
            return new GtfsTable(csv);
        }
        catch
        {
            reader.Dispose();
            throw;
        }
    }

    public static GtfsTable OpenRequired(ZipArchive zip, string fileName) =>
        Open(zip, fileName) ?? throw new InvalidDataException($"The GTFS zip has no {fileName}.");

    /// <summary>The column's ordinal, or -1 when the file does not have it.</summary>
    public int Column(string name) => _columns.TryGetValue(name, out var i) ? i : -1;

    public int RequiredColumn(string name, string fileName) =>
        Column(name) is var i and >= 0 ? i : throw new InvalidDataException($"{fileName} has no {name} column.");

    /// <summary>Rows read so far.</summary>
    public int RowCount => _rowCount;

    /// <summary>Advances to the next row, checking for cancellation every few thousand rows.</summary>
    public bool Read(CancellationToken ct = default)
    {
        if (!_csv.Read())
        {
            return false;
        }

        if (++_rowCount % CancelCheckEvery == 0)
        {
            ct.ThrowIfCancellationRequested();
        }

        return true;
    }

    public ReadOnlySpan<char> Span(int column) => column < 0 ? default : _csv.GetFieldSpan(column);

    public string Text(int column) => column < 0 ? "" : _csv.GetString(column);

    public void Dispose() => _csv.Dispose();
}
