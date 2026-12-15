using Library.Core.Model;

namespace Library.Core.Abstractions;

public interface ILibraryStore
{
    Task<Book?> GetBookAsync(string slug, CancellationToken cancellationToken);

    Task<IReadOnlyList<Book>> ListBooksAsync(string? query, CancellationToken cancellationToken);

    Task<IReadOnlyList<TocEntry>> GetTocAsync(string slug, CancellationToken cancellationToken);

    /// <summary>Inserts or updates the book row by slug and returns its id.</summary>
    Task<int> UpsertBookAsync(BookMetadata book, CancellationToken cancellationToken);

    /// <summary>Existing chunk ids for a book mapped to their content hash, for the index diff.</summary>
    Task<IReadOnlyDictionary<string, string>> GetChunkHashesAsync(int bookId, CancellationToken cancellationToken);

    /// <summary>Replaces one chapter and its chunks in a single transaction, so a crash never leaves a half chapter.</summary>
    Task ReplaceChapterAsync(
        int bookId,
        Chapter chapter,
        IReadOnlyList<EmbeddedChunk> chunks,
        CancellationToken cancellationToken);

    Task MarkIndexedAsync(int bookId, string embedModel, int chunkerVersion, CancellationToken cancellationToken);

    Task<IReadOnlyList<ChunkRecord>> ReadChunksAsync(
        string slug,
        int chapter,
        int? fromOrdinal,
        int? toOrdinal,
        CancellationToken cancellationToken);
}
