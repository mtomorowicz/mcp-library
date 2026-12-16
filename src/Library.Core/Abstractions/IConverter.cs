using Library.Core.Model;

namespace Library.Core.Abstractions;

public interface IConverter
{
    BookFormat Format { get; }

    /// <summary>Reads what identifies the book (title, authors, ISBNs) without converting it, so duplicates are found before any tool runs.</summary>
    ValueTask<BookProbe> ProbeAsync(string sourcePath, CancellationToken cancellationToken);

    /// <summary>Converts one raw book into <c>&lt;markdownRoot&gt;/&lt;slug&gt;/</c>: chapter files, assets and <c>book.json</c>.</summary>
    /// <param name="slug">The directory to write; null derives a free slug from the title.</param>
    Task<ConversionResult> ConvertAsync(string sourcePath, string markdownRoot, string? slug, CancellationToken cancellationToken);
}

/// <param name="Isbns">Every ISBN found for the copy; a PDF's copyright page may list several.</param>
public sealed record BookProbe(string Title, IReadOnlyList<string> Authors, IReadOnlyList<string> Isbns);

public sealed record ConversionResult(BookManifest Manifest, string Directory);
