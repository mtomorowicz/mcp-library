using Library.Infrastructure.Configuration;
using Library.Infrastructure.Conversion;
using Library.Infrastructure.Markdown;
using Microsoft.AspNetCore.StaticFiles;
using Microsoft.Extensions.Options;

namespace Library.Web.Reading;

/// <summary>Files of a converted book under <c>md/</c>: its images, and the chapters that are not indexed and so have no chunks.</summary>
internal sealed class BookFiles(IOptions<LibraryOptions> library)
{
    private static readonly FileExtensionContentTypeProvider ContentTypes = new();

    private string Markdown => Path.Combine(library.Value.DataRoot, "md");

    public string? FindManifest(string slug) => Find(Markdown, slug, BookManifestFile.FileName);

    /// <returns>Where the file that the book was converted from belongs, whether or not it is still there.</returns>
    public string? FindSource(string manifest) =>
        BookManifestFile.TryRead(manifest)?.Book.SourceFile is { Length: > 0 } name && Path.GetFileName(name) == name && name[0] != '.'
            ? Path.Combine(library.Value.DataRoot, "raw", name)
            : null;

    /// <returns>The Markdown of a chapter without its front matter and title, or null when there is no such file.</returns>
    public async Task<string?> ReadChapterAsync(string slug, int ordinal, CancellationToken cancellationToken)
    {
        var chapter = FindManifest(slug) is { } manifest
            ? BookManifestFile.TryRead(manifest)?.Chapters.FirstOrDefault(c => c.Ordinal == ordinal)
            : null;
        if (chapter is null || Find(Path.Combine(Markdown, slug), chapter.RelativePath) is not { } path)
        {
            return null;
        }

        var body = ChapterFrontMatter.Parse(await File.ReadAllTextAsync(path, cancellationToken)).Body;
        var end = body.IndexOf('\n', StringComparison.Ordinal);
        var first = end < 0 ? body : body[..end];
        return first.StartsWith('#') && first.TrimStart('#').Trim() == chapter.Title ? body[first.Length..] : body;
    }

    /// <returns>An image of the book with its content type, or null for anything else.</returns>
    public (string Path, string ContentType)? FindAsset(string slug, string name) =>
        Find(Markdown, slug, "assets", name) is { } path && ContentTypes.TryGetContentType(path, out var type) && type.StartsWith("image/", StringComparison.Ordinal)
            ? (path, type)
            : null;

    public Func<string, bool> PicturesOf(string slug) => name => FindAsset(slug, name) is not null;

    /// <summary>The last part must name an existing file below the folder that the other parts name, and each of those one folder only.</summary>
    private static string? Find(string root, params ReadOnlySpan<string> parts)
    {
        var folder = Path.GetFullPath(root);
        foreach (var part in parts[..^1])
        {
            if (part.Length == 0 || part[0] == '.' || part.AsSpan().ContainsAny('/', '\\'))
            {
                return null;
            }

            folder = Path.Combine(folder, part);
        }

        var path = Path.GetFullPath(Path.Combine(folder, parts[^1]));
        return path.StartsWith(folder + Path.DirectorySeparatorChar, StringComparison.Ordinal) && File.Exists(path) ? path : null;
    }
}

internal static class AssetEndpoint
{
    public static void MapAssets(this IEndpointRouteBuilder endpoints) => endpoints.MapGet("/books/{slug}/assets/{**name}", (HttpContext context, BookFiles files, string slug, string name) =>
    {
        if (files.FindAsset(slug, name) is not { } asset)
        {
            return Results.NotFound();
        }

        // An SVG opened on its own is a document; this keeps it a picture.
        context.Response.Headers.ContentSecurityPolicy = "default-src 'none'; style-src 'unsafe-inline'; sandbox";
        context.Response.Headers.CacheControl = "private, max-age=3600";
        return Results.File(asset.Path, asset.ContentType);
    });
}
