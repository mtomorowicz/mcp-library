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

        // Books are converted side by side and share the folder above this one. A book that just finished removes
        // it while it is empty, which can fall between the two folders being made here.
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                Directory.CreateDirectory(staging);
                if (Directory.Exists(staging))
                {
                    return staging;
                }
            }
            catch (DirectoryNotFoundException) when (attempt < 5)
            {
            }

            if (attempt >= 5)
            {
                throw new IOException($"Could not create the staging folder {staging}");
            }
        }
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
            if (!Directory.Exists(path))
            {
                return;
            }

            // Not "look, then delete with everything in it": another book may put its folder there in between.
            // Without recursion the delete itself refuses a folder that is no longer empty.
            Directory.Delete(path, recursive: !onlyIfEmpty);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Cleanup is best effort; a leftover staging folder is ignored by the manifest scan and replaced next time.
        }
    }
}
