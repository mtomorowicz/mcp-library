namespace Library.Core.Model;

public enum SearchMode
{
    Hybrid,
    Dense,
    Lexical,
}

public sealed record SearchRequest(
    string Query,
    int TopK = 8,
    IReadOnlyList<string>? Books = null,
    SearchMode Mode = SearchMode.Hybrid);

public sealed record SearchHit(
    string Book,
    string Title,
    int Chapter,
    string HeadingPath,
    int ChunkOrdinal,
    double Score,
    string Excerpt);

/// <summary>Ranked chunk ids per retrieval channel, best first. A channel not used by the mode is empty.</summary>
public sealed record CandidateLists(IReadOnlyList<string> Dense, IReadOnlyList<string> Lexical);

public readonly record struct RerankScore(int Index, double Score);
