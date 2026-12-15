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
    DateTimeOffset? IndexedAt);

/// <summary>What the converter writes to <c>book.json</c>; the database row is derived from it.</summary>
public sealed record BookMetadata(
    string Slug,
    string Title,
    IReadOnlyList<string> Authors,
    int? Year,
    string Language,
    string? Isbn,
    string SourceFile,
    string SourceSha256);
