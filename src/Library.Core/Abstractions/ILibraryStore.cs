using Library.Core.Model;

namespace Library.Core.Abstractions;

public interface ILibraryStore
{
    Task<Book?> GetBookAsync(string slug, CancellationToken cancellationToken);

    /// <param name="query">Case-insensitive substring over title, slug and authors; null for all.</param>
    /// <param name="tag">Only books carrying this tag; null for all.</param>
    Task<IReadOnlyList<Book>> ListBooksAsync(string? query, string? tag, CancellationToken cancellationToken);

    /// <summary>Stores the generated catalogue entry of a book with the vector of its text under the given embedding model.</summary>
    Task SetBookSummaryAsync(int bookId, string summary, IReadOnlyList<string> tags, ReadOnlyMemory<float> embedding, string embedModel, CancellationToken cancellationToken);

    Task<IReadOnlyList<TocEntry>> GetTocAsync(string slug, CancellationToken cancellationToken);

    /// <summary>Inserts or updates the book row by slug and returns its id.</summary>
    Task<int> UpsertBookAsync(BookMetadata book, CancellationToken cancellationToken);

    /// <summary>Existing chunks of a book with their content hashes, for the index diff.</summary>
    Task<IReadOnlyList<ChunkHash>> GetChunkHashesAsync(int bookId, CancellationToken cancellationToken);

    /// <summary>Stored vectors for the given chunk ids, so unchanged text is never embedded twice.</summary>
    Task<IReadOnlyDictionary<string, ReadOnlyMemory<float>>> GetEmbeddingsAsync(IReadOnlyList<string> ids, CancellationToken cancellationToken);

    /// <summary>Replaces one chapter and its chunks in a single transaction, so a crash never leaves a half chapter.</summary>
    /// <param name="textSearchConfig">PostgreSQL regconfig name for the chunks' <c>tsvector</c>, from <c>TextSearchConfig.For</c>.</param>
    Task ReplaceChapterAsync(int bookId, Chapter chapter, IReadOnlyList<EmbeddedChunk> chunks, string textSearchConfig, CancellationToken cancellationToken);

    /// <summary>Removes chapters (and their chunks) that the book no longer has.</summary>
    Task DeleteChaptersExceptAsync(int bookId, IReadOnlyList<int> ordinals, CancellationToken cancellationToken);

    /// <summary>Drops every chunk of a book and clears its index stamp; the next index run rebuilds from scratch.</summary>
    Task DeleteChunksAsync(int bookId, CancellationToken cancellationToken);

    /// <summary>Stores the number the book gives each chapter, by chapter ordinal; null for a chapter it does not number.</summary>
    Task SetChapterNumbersAsync(int bookId, IReadOnlyDictionary<int, int?> numbers, CancellationToken cancellationToken);

    Task MarkIndexedAsync(int bookId, string embedModel, int chunkerVersion, CancellationToken cancellationToken);

    /// <summary>Removes the book with its chapters and chunks; false when no book has that slug.</summary>
    Task<bool> DeleteBookAsync(string slug, CancellationToken cancellationToken);

    Task<IReadOnlyList<ChunkRecord>> ReadChunksAsync(string slug, int chapter, int? fromOrdinal, int? toOrdinal, CancellationToken cancellationToken);

    Task<IReadOnlyList<BookIndexStatus>> GetIndexStatusAsync(CancellationToken cancellationToken);

    /// <summary>The chapters of all books, in the order of <see cref="ListBooksAsync"/> and of the chapters.</summary>
    Task<IReadOnlyList<ChapterSize>> GetChapterSizesAsync(CancellationToken cancellationToken);
}

public sealed record ChapterSize(string Slug, int Ordinal, int Tokens, bool Skip);

public sealed record ChunkHash(string Id, int Chapter, string ContentSha256, string TextSearchConfig);

/// <param name="ChaptersWithoutChunks">Indexable chapters that have no chunks yet: the "missing embeddings" count.</param>
public sealed record BookIndexStatus(
    string Slug,
    int Chapters,
    int IndexableChapters,
    int Chunks,
    int ChaptersWithoutChunks,
    string? EmbedModel,
    int? ChunkerVersion,
    DateTimeOffset? IndexedAt);
