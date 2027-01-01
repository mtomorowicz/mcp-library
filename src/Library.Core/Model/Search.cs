namespace Library.Core.Model;

public enum SearchMode
{
    Hybrid,
    Dense,
    Lexical,
}

/// <param name="Rerank">False skips the cross-encoder and returns the fused order; used for evaluation, not by the MCP tool.</param>
public sealed record SearchRequest(
    string Query,
    int TopK = 8,
    IReadOnlyList<string>? Books = null,
    SearchMode Mode = SearchMode.Hybrid,
    bool Rerank = true,
    double? LexicalWeight = null);

/// <param name="Chapter">The chapter's address (its ordinal), not the number the book gives it.</param>
/// <param name="Citation">How to cite the passage, with the book's own chapter number: "Title, ch. 6 › heading".</param>
public sealed record SearchHit(
    string Book,
    string Title,
    int Chapter,
    string HeadingPath,
    int ChunkOrdinal,
    double Score,
    string Excerpt,
    string Citation);

/// <summary>Ranked chunk ids per retrieval channel, best first. A channel not used by the mode is empty.</summary>
/// <summary>A book that had candidates in the reranked pool, whether or not any of them survived the per-book cap.</summary>
public sealed record BookMatch(string Slug, string Title, double BestScore, int Hits);

public sealed record SearchOutcome(IReadOnlyList<SearchHit> Hits, IReadOnlyList<BookMatch> BooksMatched);

public sealed record CandidateLists(IReadOnlyList<string> Dense, IReadOnlyList<string> Lexical);

public sealed record FusedCandidate(string Id, double Score);

public readonly record struct RerankScore(int Index, double Score);

/// <summary>A contiguous run of chunks from one chapter, rendered as Markdown with no overlap between chunks.</summary>
/// <param name="FromChunk">Null when the chapter (or the requested range) has no chunks.</param>
/// <param name="TruncatedAtChunk">Ordinal of the first chunk left out because of the token cap; null when nothing was cut.</param>
public sealed record Section(
    string Book,
    string BookTitle,
    int Chapter,
    string ChapterTitle,
    int? FromChunk,
    int? ToChunk,
    int Tokens,
    int? TruncatedAtChunk,
    string Markdown);
