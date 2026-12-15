namespace Library.Infrastructure.Conversion;

/// <summary>
/// Chapters are rendered into a staging directory under the Markdown root and moved into place only once the manifest
/// exists, so a failed conversion never leaves a half-written book directory that would push the next attempt to "slug-2".
/// </summary>
internal static class BookOutput
{
    private const string StagingFolder = ".staging";

    public static string Stage(string markdownRoot, string slug)
    {
        var staging = Path.Combine(markdownRoot, StagingFolder, slug);
        if (Directory.Exists(staging))
        {
            Directory.Delete(staging, recursive: true);
        }

        Directory.CreateDirectory(staging);
        return staging;
    }

    /// <summary>Replaces the final directory wholesale, so stale chapter files from an earlier conversion disappear too.</summary>
    public static void Commit(string staging, string bookDirectory)
    {
        if (Directory.Exists(bookDirectory))
        {
            Directory.Delete(bookDirectory, recursive: true);
        }

        Directory.Move(staging, bookDirectory);
        Discard(Path.GetDirectoryName(staging)!, onlyIfEmpty: true);
    }

    public static void Discard(string path, bool onlyIfEmpty = false)
    {
        try
        {
            if (!Directory.Exists(path) || (onlyIfEmpty && Directory.EnumerateFileSystemEntries(path).Any()))
            {
                return;
            }

            Directory.Delete(path, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Cleanup is best effort; a leftover staging folder is ignored by the manifest scan and replaced next time.
        }
    }
}
