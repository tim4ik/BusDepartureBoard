using System.IO.Compression;

namespace BusDepartureBoard.Bods.Gtfs;

/// <summary>Which <c>service_id</c>s run on which dates: weekday flags within a date range, plus add/remove exceptions.</summary>
internal sealed class ServiceCalendar
{
    private sealed record Rule(bool[] Days, DateOnly Start, DateOnly End);

    private readonly Dictionary<string, Rule> _rules = new(StringComparer.Ordinal);
    private readonly Dictionary<DateOnly, HashSet<string>> _added = [];
    private readonly Dictionary<DateOnly, HashSet<string>> _removed = [];

    /// <summary>Reads calendar.txt and, for <paramref name="dates"/> only, calendar_dates.txt. Either file may be absent.</summary>
    public static ServiceCalendar Load(ZipArchive zip, IReadOnlyCollection<DateOnly> dates)
    {
        var calendar = new ServiceCalendar();

        using (var table = GtfsTable.Open(zip, "calendar.txt"))
        {
            if (table is not null)
            {
                var id = table.RequiredColumn("service_id", "calendar.txt");
                var days = new[] { "sunday", "monday", "tuesday", "wednesday", "thursday", "friday", "saturday" }
                    .Select(table.Column).ToArray(); // indexed by DayOfWeek
                var start = table.RequiredColumn("start_date", "calendar.txt");
                var end = table.RequiredColumn("end_date", "calendar.txt");
                while (table.Read())
                {
                    if (!GtfsFormat.TryParseDate(table.Span(start), out var from) ||
                        !GtfsFormat.TryParseDate(table.Span(end), out var to))
                    {
                        continue;
                    }

                    var flags = new bool[7];
                    for (var d = 0; d < 7; d++)
                    {
                        var span = table.Span(days[d]).Trim();
                        flags[d] = span.Length == 1 && span[0] == '1';
                    }

                    calendar._rules[table.Text(id)] = new Rule(flags, from, to);
                }
            }
        }

        using (var table = GtfsTable.Open(zip, "calendar_dates.txt"))
        {
            if (table is not null)
            {
                var id = table.RequiredColumn("service_id", "calendar_dates.txt");
                var date = table.RequiredColumn("date", "calendar_dates.txt");
                var type = table.RequiredColumn("exception_type", "calendar_dates.txt");
                while (table.Read())
                {
                    if (!GtfsFormat.TryParseDate(table.Span(date), out var d) || !dates.Contains(d))
                    {
                        continue;
                    }

                    var bucket = table.Span(type).Trim() switch
                    {
                        "1" => calendar._added,
                        "2" => calendar._removed,
                        _ => null,
                    };
                    if (bucket is null)
                    {
                        continue;
                    }

                    if (!bucket.TryGetValue(d, out var set))
                    {
                        bucket[d] = set = new HashSet<string>(StringComparer.Ordinal);
                    }

                    set.Add(table.Text(id));
                }
            }
        }

        return calendar;
    }

    /// <summary>Whether a service runs on a date: an addition wins, then a removal, then the weekly rule.</summary>
    public bool IsActive(string serviceId, DateOnly date)
    {
        if (_added.TryGetValue(date, out var added) && added.Contains(serviceId))
        {
            return true;
        }

        if (_removed.TryGetValue(date, out var removed) && removed.Contains(serviceId))
        {
            return false;
        }

        return _rules.TryGetValue(serviceId, out var rule) &&
            date >= rule.Start && date <= rule.End && rule.Days[(int)date.DayOfWeek];
    }

    /// <summary>Last date of the weekly rule, or null for a service that only has calendar_dates entries.</summary>
    public DateOnly? EndDate(string serviceId) => _rules.TryGetValue(serviceId, out var r) ? r.End : null;
}
