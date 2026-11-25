namespace BusDepartureBoard.Bods;

/// <summary>
/// Replaces a cached file from a download without ever destroying the last good copy: the body streams to
/// <c>&lt;path&gt;.tmp</c>, is checked, and only then moved over the cached file. Any failure deletes the temp file and
/// leaves the cached one as it was.
/// </summary>
internal static class CachedDownload
{
    /// <summary>
    /// Saves <paramref name="response"/>'s body to <paramref name="path"/> once <paramref name="verify"/> accepts the temp
    /// file (it throws to reject it). Returns the number of bytes written.
    /// </summary>
    public static async Task<long> ReplaceAsync(
        HttpResponseMessage response, string path, Action<string> verify, CancellationToken ct)
    {
        var temp = TempPathFor(path);
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
            long bytes;
            await using (var input = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false))
            await using (var output = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 16, useAsync: true))
            {
                await input.CopyToAsync(output, 1 << 16, ct).ConfigureAwait(false);
                bytes = output.Length;
            }

            verify(temp);
            File.Move(temp, path, overwrite: true);
            return bytes;
        }
        catch
        {
            TryDelete(temp);
            throw;
        }
    }

    public static string TempPathFor(string path) => path + ".tmp";

    /// <summary>Best effort: a file that cannot be deleted now is overwritten by the next download.</summary>
    public static void TryDelete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }
}
