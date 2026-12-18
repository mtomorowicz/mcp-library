using Library.Core.Abstractions;

namespace Library.Web.Reading;

/// <param name="Chapters">Ordinal, tokens, and 1 when the chapter is searched.</param>
internal sealed record Die(string Book, IReadOnlyList<int[]> Chapters);

internal static class DieEndpoint
{
    public const string Path = "/api/dies";

    /// <summary>What silicon.js draws the books from. An array, because the order of the books is their place on the wafer.</summary>
    public static void MapDies(this IEndpointRouteBuilder endpoints) => endpoints.MapGet(Path, async (HttpContext context, ILibraryStore store) =>
    {
        context.Response.Headers.CacheControl = "no-store";
        var sizes = await store.GetChapterSizesAsync(context.RequestAborted);
        return TypedResults.Json(sizes.GroupBy(c => c.Slug, StringComparer.Ordinal).Select(b => new Die(b.Key, [.. b.Select(c => new[] { c.Ordinal, c.Tokens, c.Skip ? 0 : 1 })])));
    });
}
