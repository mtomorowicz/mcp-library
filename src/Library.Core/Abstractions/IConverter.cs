using Library.Core.Model;

namespace Library.Core.Abstractions;

public interface IConverter
{
    BookFormat Format { get; }

    /// <summary>Converts one raw book into <c>md/&lt;slug&gt;/</c> chapter files and <c>book.json</c>.</summary>
    Task<ConversionResult> ConvertAsync(string sourcePath, string outputDirectory, CancellationToken cancellationToken);
}

public sealed record ConversionResult(BookMetadata Book, IReadOnlyList<ConvertedChapter> Chapters);

/// <param name="SourcePages">Page range in the original, PDFs only.</param>
public sealed record ConvertedChapter(
    int Ordinal,
    string Title,
    string RelativePath,
    int Tokens,
    bool SkipIndex,
    string? SourcePages);
