namespace BusDepartureBoard.Bods;

/// <summary>Text fields as the feeds deliver them, and exceptions as the logs and the health endpoint show them.</summary>
internal static class FeedText
{
    /// <summary>Trimmed text, or null for null, empty or whitespace.</summary>
    public static string? NullIfBlank(string? text) => string.IsNullOrWhiteSpace(text) ? null : text.Trim();

    /// <summary>
    /// <c>Type: message</c>, with every occurrence of <paramref name="secret"/> (raw and URL-escaped) replaced by <c>***</c>.
    /// The BODS key travels in the query string, so an exception that quotes the URL would otherwise leak it.
    /// </summary>
    public static string Describe(Exception ex, string? secret = null)
    {
        var message = ex.Message;
        if (!string.IsNullOrEmpty(secret))
        {
            message = message.Replace(secret, "***", StringComparison.Ordinal)
                .Replace(Uri.EscapeDataString(secret), "***", StringComparison.Ordinal);
        }

        return $"{ex.GetType().Name}: {message}";
    }
}
