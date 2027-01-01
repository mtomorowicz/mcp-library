using System.Globalization;

namespace Library.Infrastructure.Search;

public static class ReaderLink
{
    // The id the reader gives the passage named by ?chunk=, Library.Web's BookMarkdown.HitId.
    public const string Anchor = "hit";

    /// <summary>An address a path can be put behind: what comes after it in a link would otherwise land in a query, and a password in every hit.</summary>
    public static bool IsBase(string readerUrl) =>
        Uri.TryCreate(readerUrl.Trim(), UriKind.Absolute, out var url)
        && (url.Scheme == Uri.UriSchemeHttp || url.Scheme == Uri.UriSchemeHttps)
        && url.UserInfo.Length == 0 && url.Query.Length == 0 && url.Fragment.Length == 0;

    public static string? To(string? readerUrl, string slug, int chapter, int chunk) =>
        string.IsNullOrWhiteSpace(readerUrl)
            ? null
            : string.Create(CultureInfo.InvariantCulture, $"{readerUrl.Trim().TrimEnd('/')}/books/{Uri.EscapeDataString(slug)}/{chapter}?chunk={chunk}#{Anchor}");
}
