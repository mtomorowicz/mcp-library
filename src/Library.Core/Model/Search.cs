namespace Library.Core.Model;

public enum SearchMode
{
    Hybrid,
    Dense,
    Lexical,
}

/// <param name="Rerank">False skips the cross-encoder and returns the fused order; used for evaluation, not by the MCP tool.</param>
/// <param name="Tag">Only books carrying this subject tag; with <paramref name="Books"/>, the books that are in both.</param>
public sealed record SearchRequest(
    string Query,
    int TopK = 8,
    IReadOnlyList<string>? Books = null,
    SearchMode Mode = SearchMode.Hybrid,
    bool Rerank = true,
    double? LexicalWeight = null,
    string? Tag = null);

public static class SearchConfidence
{
    public const string High = "high";
    public const string Medium = "medium";
    public const string Low = "low";
}

/// <param name="Chapter">The chapter's address (its ordinal), not the number the book gives it.</param>
/// <param name="Citation">How to cite the passage, with the book's own chapter number: "Title, ch. 6 › heading".</param>
/// <param name="Url">The page of the web UI that shows the passage; null when the server was not told where the web UI is.</param>
public sealed record SearchHit(
    string Book,
    string Title,
    int Chapter,
    string HeadingPath,
    int ChunkOrdinal,
    double Score,
    string Excerpt,
    string Citation,
    string? Url = null);

/// <summary>Ranked chunk ids per retrieval channel, best first. A channel not used by the mode is empty.</summary>
/// <summary>A book that had candidates in the reranked pool, whether or not any of them survived the per-book cap.</summary>
public sealed record BookMatch(string Slug, string Title, double BestScore, int Hits);

/// <param name="Reranked">False when the hits are in fused order: the reranker was not asked or did not answer. Such scores say nothing about how good a hit is.</param>
/// <param name="Confidence">How well the best hit answers the query, from its rerank score; null when not reranked or nothing was found.</param>
public sealed record SearchOutcome(IReadOnlyList<SearchHit> Hits, IReadOnlyList<BookMatch> BooksMatched, bool Reranked = true, string? Confidence = null);

public sealed record CandidateLists(IReadOnlyList<string> Dense, IReadOnlyList<string> Lexical);

public sealed record FusedCandidate(string Id, double Score);

public readonly record struct RerankScore(int Index, double Score);

/// <summary>A contiguous run of chunks from one chapter, rendered as Markdown with no overlap between chunks.</summary>
/// <param name="FromChunk">Null when the chapter (or the requested range) has no chunks.</param>
/// <param name="TruncatedAtChunk">Ordinal of the first chunk left out because of the token cap; null when nothing was cut.</param>
/// <param name="Skip">True for a chapter kept out of search (front matter, references, index): read from its file, with chunks cut for this answer.</param>
public sealed record Section(
    string Book,
    string BookTitle,
    int Chapter,
    string ChapterTitle,
    int? FromChunk,
    int? ToChunk,
    int Tokens,
    int? TruncatedAtChunk,
    string Markdown,
    bool Skip = false);
