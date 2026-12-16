namespace Library.Core.Model;

public sealed record Book(
    int Id,
    string Slug,
    string Title,
    IReadOnlyList<string> Authors,
    int? Year,
    string Language,
    string SourceSha256,
    string? EmbedModel,
    int? ChunkerVersion,
    DateTimeOffset? IndexedAt)
{
    /// <summary>Publisher's blurb from the EPUB metadata, when the source carried one.</summary>
    public string? Description { get; init; }

    /// <summary>Generated catalogue summary; null until generate-index has run for this book.</summary>
    public string? Summary { get; init; }

    public IReadOnlyList<string> Tags { get; init; } = [];

    /// <summary>Embedding model behind the stored summary vector; differs from the current model after a model switch.</summary>
    public string? SummaryEmbedModel { get; init; }
}

/// <summary>What the converter writes to <c>book.json</c>; the database row is derived from it.</summary>
public sealed record BookMetadata(
    string Slug,
    string Title,
    IReadOnlyList<string> Authors,
    int? Year,
    string Language,
    string? Isbn,
    string SourceFile,
    string SourceSha256)
{
    public string? Description { get; init; }
}
