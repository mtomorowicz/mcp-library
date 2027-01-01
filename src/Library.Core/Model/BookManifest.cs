namespace Library.Core.Model;

/// <summary>Contents of <c>book.json</c>: everything the indexer needs without re-reading the raw file.</summary>
/// <param name="Warnings">What the conversion dropped or guessed, one sentence each; null in a manifest written before they were recorded.</param>
public sealed record BookManifest(
    BookMetadata Book,
    BookFormat Format,
    string Converter,
    DateTimeOffset ConvertedAt,
    IReadOnlyList<ConvertedChapter> Chapters,
    IReadOnlyList<string>? Warnings = null);

/// <param name="RelativePath">Chapter file relative to the book directory, forward slashes.</param>
/// <param name="SourcePages">Page range in the original, PDFs only.</param>
public sealed record ConvertedChapter(
    int Ordinal,
    string Title,
    string RelativePath,
    int Tokens,
    bool SkipIndex,
    string? SourcePages);
