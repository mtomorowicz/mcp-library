using System.Collections.Concurrent;
using System.Globalization;
using Library.Infrastructure.Conversion.Epub;

namespace Library.Web.Reading;

/// <summary>The covers of the EPUBs in <c>raw/</c>. Whether a book has one is remembered for as long as neither of its files changes.</summary>
internal sealed class Covers(BookFiles files)
{
    private readonly ConcurrentDictionary<string, Known> known = new(StringComparer.Ordinal);

    /// <returns>The address changes with the source file, so a browser may keep the picture. Null for a book without a cover.</returns>
    public string? UrlOf(string slug)
    {
        if (files.FindManifest(slug) is not { } manifest)
        {
            return null;
        }

        var converted = File.GetLastWriteTimeUtc(manifest);
        if (!known.TryGetValue(slug, out var book) || book.Converted != converted || book.Source is not null && File.GetLastWriteTimeUtc(book.Source) != book.Written)
        {
            var source = files.FindSource(manifest);
            var written = source is null ? default : File.GetLastWriteTimeUtc(source);
            book = known[slug] = new Known(converted, source, written, source is null || EpubCover.Read(source) is null
                ? null
                : string.Create(CultureInfo.InvariantCulture, $"/books/{slug}/cover?v={written.Ticks:x}"));
        }

        return book.Url;
    }

    public EpubCover? Read(string slug) => files.FindManifest(slug) is { } manifest && files.FindSource(manifest) is { } source ? EpubCover.Read(source) : null;

    /// <param name="Source">Also set when the file is gone, so that its return is noticed.</param>
    private sealed record Known(DateTime Converted, string? Source, DateTime Written, string? Url);
}

internal static class CoverEndpoint
{
    public static void MapCovers(this IEndpointRouteBuilder endpoints) => endpoints.MapGet("/books/{slug}/cover", (HttpContext context, Covers covers, string slug) =>
    {
        if (covers.Read(slug) is not { } cover)
        {
            return Results.NotFound();
        }

        context.Response.Headers.CacheControl = "private, max-age=2592000";
        return Results.Bytes(cover.Content, cover.ContentType);
    });
}
