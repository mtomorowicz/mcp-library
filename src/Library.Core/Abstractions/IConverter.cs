using Library.Core.Model;

namespace Library.Core.Abstractions;

public interface IConverter
{
    BookFormat Format { get; }

    /// <summary>Reads what identifies the book (title, authors, ISBNs) without converting it, so duplicates are found before any tool runs.</summary>
    ValueTask<BookProbe> ProbeAsync(string sourcePath, CancellationToken cancellationToken);

    /// <summary>Converts one raw book into <c>&lt;markdownRoot&gt;/&lt;slug&gt;/</c>: chapter files, assets and <c>book.json</c>.</summary>
    /// <param name="manual">Slug, title and authors fixed by hand; null derives them from the book.</param>
    Task<ConversionResult> ConvertAsync(string sourcePath, string markdownRoot, BookOverrides? manual, CancellationToken cancellationToken);
}

/// <param name="Title">Null when the file carries no title of its own; the caller decides whether a file name or an override stands in.</param>
/// <param name="Isbns">Every ISBN found for the copy; a PDF's copyright page may list several.</param>
/// <param name="Year">Publication year when the file says it: dc:date in an EPUB, the copyright line beside the ISBN in a PDF.</param>
public sealed record BookProbe(string? Title, IReadOnlyList<string> Authors, IReadOnlyList<string> Isbns, int? Year = null);

/// <summary>What a human fixed by hand for one file, for a book whose own metadata is missing or wrong.</summary>
public sealed record BookOverrides(string? Slug = null, string? Title = null, IReadOnlyList<string>? Authors = null);

public sealed record ConversionResult(BookManifest Manifest, string Directory);
