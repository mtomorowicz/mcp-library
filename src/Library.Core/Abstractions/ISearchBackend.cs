using Library.Core.Model;

namespace Library.Core.Abstractions;

public interface ISearchBackend
{
    /// <summary>One round trip returning the dense and lexical candidate lists; fusion happens in Core.</summary>
    Task<CandidateLists> FindCandidatesAsync(
        ReadOnlyMemory<float> queryEmbedding,
        string queryText,
        IReadOnlyList<int>? bookIds,
        SearchMode mode,
        CancellationToken cancellationToken);

    Task<IReadOnlyList<ChunkRecord>> LoadChunksAsync(IReadOnlyList<string> chunkIds, CancellationToken cancellationToken);
}
