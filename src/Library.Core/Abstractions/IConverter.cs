using Library.Core.Model;

namespace Library.Core.Abstractions;

public interface IConverter
{
    BookFormat Format { get; }

    /// <summary>Reads what identifies the book (title, authors, ISBN) without converting it, so duplicates are found before any tool runs.</summary>
    BookProbe Probe(string sourcePath);

    /// <summary>Converts one raw book into <c>&lt;markdownRoot&gt;/&lt;slug&gt;/</c>: chapter files, assets and <c>book.json</c>.</summary>
    /// <param name="slug">The directory to write; null derives a free slug from the title.</param>
    Task<ConversionResult> ConvertAsync(string sourcePath, string markdownRoot, string? slug, CancellationToken cancellationToken);
}

public sealed record BookProbe(string Title, IReadOnlyList<string> Authors, string? Isbn);

public sealed record ConversionResult(BookManifest Manifest, string Directory);
