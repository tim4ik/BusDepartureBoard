using BusDepartureBoard.Domain;

namespace BusDepartureBoard.Bods.Gtfs;

/// <summary>Turns the raw stop_times rows of one trip into <see cref="TripStopTime"/>s with every time filled in.</summary>
internal static class StopTimeInterpolator
{
    /// <summary>
    /// Sorts rows by sequence and fills the times. A blank arrival or departure copies the other; a stop with neither is
    /// interpolated linearly by position between its neighbours and is not a timepoint. Leading and trailing blanks copy
    /// the nearest known time. Returns null if the trip has fewer than two stops or no times at all.
    /// </summary>
    public static TripStopTime[]? Build(IEnumerable<RawStopTime> source)
    {
        var rows = source.OrderBy(r => r.Sequence).ToArray();
        if (rows.Length < 2)
        {
            return null;
        }

        var arrival = new int[rows.Length];
        var departure = new int[rows.Length];
        var known = new bool[rows.Length];
        for (var i = 0; i < rows.Length; i++)
        {
            var a = rows[i].Arrival;
            var d = rows[i].Departure;
            arrival[i] = a >= 0 ? a : d;
            departure[i] = d >= 0 ? d : a;
            known[i] = a >= 0 || d >= 0;
        }

        var firstKnown = Array.IndexOf(known, true);
        if (firstKnown < 0)
        {
            return null;
        }

        var lastKnown = Array.LastIndexOf(known, true);
        FillEnds(arrival, departure, firstKnown, lastKnown);
        FillGaps(arrival, departure, known, firstKnown, lastKnown);

        var times = new TripStopTime[rows.Length];
        for (var i = 0; i < rows.Length; i++)
        {
            times[i] = new TripStopTime(
                rows[i].StopId,
                arrival[i],
                departure[i],
                IsTimepoint: known[i] && rows[i].IsTimepoint,
                CanBoard: rows[i].CanBoard && i < rows.Length - 1);
        }

        return times;
    }

    private static void FillEnds(int[] arrival, int[] departure, int firstKnown, int lastKnown)
    {
        for (var i = 0; i < firstKnown; i++)
        {
            arrival[i] = departure[i] = arrival[firstKnown];
        }

        for (var i = lastKnown + 1; i < arrival.Length; i++)
        {
            arrival[i] = departure[i] = departure[lastKnown];
        }
    }

    private static void FillGaps(int[] arrival, int[] departure, bool[] known, int firstKnown, int lastKnown)
    {
        var previous = firstKnown;
        for (var i = firstKnown + 1; i <= lastKnown; i++)
        {
            if (!known[i])
            {
                continue;
            }

            for (var gap = previous + 1; gap < i; gap++)
            {
                var fraction = (double)(gap - previous) / (i - previous);
                var time = (int)Math.Round(departure[previous] + fraction * (arrival[i] - departure[previous]));
                arrival[gap] = departure[gap] = time;
            }

            previous = i;
        }
    }
}
