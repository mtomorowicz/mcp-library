namespace Library.Infrastructure.Conversion;

/// <summary>
/// Chapters are rendered into a staging directory under the Markdown root and moved into place only once the manifest
/// exists, so a failed conversion never leaves a half-written book directory that would push the next attempt to "slug-2".
/// </summary>
internal static class BookOutput
{
    private const string StagingFolder = ".staging";

    // No slug ends like this: a slug has no dot.
    private const string ReplacedSuffix = ".replaced";

    /// <summary>
    /// The folder above the returned one is shared by every book being converted and is never removed: tidying it
    /// away when one book finished took it from under the next, and on Windows a folder being deleted refuses a
    /// new one inside it for a moment. Empty, it is ignored by everything that reads the shelf.
    /// </summary>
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

    /// <summary>
    /// Replaces the final directory wholesale, so stale chapter files from an earlier conversion disappear too.
    /// The old directory is deleted only once the new one is in place: deleted first, a file in it that another
    /// program held open left a book with that one file and nothing else.
    /// </summary>
    public static void Commit(string staging, string bookDirectory)
    {
        if (!Directory.Exists(bookDirectory))
        {
            Directory.Move(staging, bookDirectory);
            return;
        }

        var replaced = staging + ReplacedSuffix;
        if (Directory.Exists(replaced))
        {
            Directory.Delete(replaced, recursive: true);
        }

        Directory.Move(bookDirectory, replaced);
        try
        {
            Directory.Move(staging, bookDirectory);
        }
        catch
        {
            Directory.Move(replaced, bookDirectory);
            throw;
        }

        Discard(replaced);
    }

    public static void Discard(string path)
    {
        try
        {
            if (Directory.Exists(path))
            {
                Directory.Delete(path, recursive: true);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Cleanup is best effort; a leftover staging folder is ignored by the manifest scan and replaced next time.
        }
    }
}
