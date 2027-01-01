using System.Globalization;

namespace Library.Infrastructure.Search;

public static class ReaderLink
{
    // The id the reader gives the passage named by ?chunk=, Library.Web's BookMarkdown.HitId.
    public const string Anchor = "hit";

    public static string? To(string? readerUrl, string slug, int chapter, int chunk) =>
        string.IsNullOrWhiteSpace(readerUrl)
            ? null
            : string.Create(CultureInfo.InvariantCulture, $"{readerUrl.Trim().TrimEnd('/')}/books/{Uri.EscapeDataString(slug)}/{chapter}?chunk={chunk}#{Anchor}");
}
