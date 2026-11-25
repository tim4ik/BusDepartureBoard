using System.Globalization;

namespace BusDepartureBoard.Replay;

/// <summary>
/// The command line every audit shares: positional arguments, and <c>--flag value</c> options that may repeat. A flag not
/// in the audit's list is taken as a positional argument, so the audit's own usage check reports it.
/// </summary>
internal sealed class AuditArgs
{
    private readonly Dictionary<string, List<string>> _values = new(StringComparer.Ordinal);

    public List<string> Positional { get; } = [];

    /// <summary>The <c>--date</c> value, when one was given.</summary>
    public DateOnly? Date { get; private set; }

    /// <summary>The <c>--config</c> value, when one was given.</summary>
    public string? Config => Last("--config");

    /// <summary>The last value given for <paramref name="flag"/>, or null.</summary>
    public string? Last(string flag) => _values.TryGetValue(flag, out var list) ? list[^1] : null;

    /// <summary>Every value given for <paramref name="flag"/>, in order.</summary>
    public IReadOnlyList<string> All(string flag) => _values.TryGetValue(flag, out var list) ? list : [];

    /// <summary>
    /// Parses <paramref name="args"/>, accepting the given flags plus <c>--date</c> and <c>--config</c>. Returns null, with
    /// the reason in <paramref name="error"/>, for a flag with no value or a date not written <c>yyyy-MM-dd</c>.
    /// </summary>
    public static AuditArgs? Parse(string[] args, IReadOnlyCollection<string> flags, out string? error)
    {
        error = null;
        var result = new AuditArgs();
        for (var i = 0; i < args.Length; i++)
        {
            var arg = args[i];
            if (arg is not ("--date" or "--config") && !flags.Contains(arg))
            {
                result.Positional.Add(arg);
                continue;
            }

            if (i + 1 >= args.Length)
            {
                error = $"{arg} needs a value.";
                return null;
            }

            var value = args[++i];
            if (arg == "--date")
            {
                if (!DateOnly.TryParseExact(value, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date))
                {
                    error = "--date must be yyyy-MM-dd.";
                    return null;
                }

                result.Date = date;
            }

            if (!result._values.TryGetValue(arg, out var list))
            {
                result._values[arg] = list = [];
            }

            list.Add(value);
        }

        return result;
    }
}
