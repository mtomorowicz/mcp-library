using Library.Core.Chunking;

namespace Library.Core.Search;

/// <summary>How a passage is cited: by the number the book gives the chapter, never by the chapter's address.</summary>
public static class Citation
{
    /// <summary>"ch. 6" where the book numbers the chapter, else the chapter's title ("Appendix A Setup").</summary>
    public static string Chapter(int? number, string title) =>
        number is { } n ? string.Create(System.Globalization.CultureInfo.InvariantCulture, $"ch. {n}") : title;

    /// <summary>"Title, ch. 6 › heading › subheading"; the heading path loses the book and chapter titles it starts with.</summary>
    public static string Of(string bookTitle, int? chapterNumber, string chapterTitle, string headingPath)
    {
        var rest = headingPath;
        foreach (var lead in new[] { bookTitle, chapterTitle })
        {
            if (string.Equals(rest, lead, StringComparison.Ordinal))
            {
                rest = "";
            }
            else if (rest.StartsWith(lead + HeadingChunker.PathSeparator, StringComparison.Ordinal))
            {
                rest = rest[(lead.Length + HeadingChunker.PathSeparator.Length)..];
            }
        }

        var chapter = $"{bookTitle}, {Chapter(chapterNumber, chapterTitle)}";
        return rest.Length == 0 ? chapter : chapter + HeadingChunker.PathSeparator + rest;
    }
}
