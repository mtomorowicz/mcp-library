using Library.Core.Model;

namespace Library.Core.Eval;

/// <param name="Rank">1-based position of the first accepted hit in the list the agent receives; null when none.</param>
/// <param name="BookRank">Position of the first accepted book among the distinct books in hit order.</param>
/// <param name="ChapterRankInBook">Position of the first accepted chapter among the distinct chapters of accepted books, in hit order.</param>
public sealed record QueryOutcome(string QueryId, int? Rank, int? BookRank, int? ChapterRankInBook, double LatencyMs);

public sealed record ModeSummary(
    string Mode,
    int Queries,
    int HitAt3,
    double Mrr,
    int BookInTop3,
    int ChapterInTop3WithinBook,
    double P50Ms,
    double P95Ms)
{
    public double HitAt3Rate => Queries == 0 ? 0 : (double)HitAt3 / Queries;
}

public static class EvalScoring
{
    public static QueryOutcome Score(EvalQuery query, IReadOnlyList<SearchHit> hits, double latencyMs)
    {
        ArgumentNullException.ThrowIfNull(query);
        ArgumentNullException.ThrowIfNull(hits);

        int? rank = null;
        int? bookRank = null;
        int? chapterRank = null;
        var books = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var chaptersInAcceptedBooks = new HashSet<(string, int)>();
        for (var i = 0; i < hits.Count; i++)
        {
            var hit = hits[i];
            var accepted = query.Accepts(hit.Book, hit.Chapter);
            rank ??= accepted ? i + 1 : null;

            if (books.Add(hit.Book) && bookRank is null && query.AcceptsBook(hit.Book))
            {
                bookRank = books.Count;
            }

            if (query.AcceptsBook(hit.Book) && chaptersInAcceptedBooks.Add((hit.Book.ToUpperInvariant(), hit.Chapter)) && chapterRank is null && accepted)
            {
                chapterRank = chaptersInAcceptedBooks.Count;
            }
        }

        return new QueryOutcome(query.Id, rank, bookRank, chapterRank, latencyMs);
    }

    public static ModeSummary Summarise(string mode, IReadOnlyList<QueryOutcome> outcomes)
    {
        ArgumentNullException.ThrowIfNull(outcomes);
        if (outcomes.Count == 0)
        {
            return new ModeSummary(mode, 0, 0, 0, 0, 0, 0, 0);
        }

        var latencies = outcomes.Select(o => o.LatencyMs).ToList();
        return new ModeSummary(
            mode,
            outcomes.Count,
            outcomes.Count(o => o.Rank is <= 3),
            outcomes.Average(o => o.Rank is { } r ? 1.0 / r : 0),
            outcomes.Count(o => o.BookRank is <= 3),
            outcomes.Count(o => o.ChapterRankInBook is <= 3),
            Percentile(latencies, 0.5),
            Percentile(latencies, 0.95));
    }

    public static double Percentile(IReadOnlyList<double> values, double p)
    {
        ArgumentNullException.ThrowIfNull(values);
        if (values.Count == 0)
        {
            return 0;
        }

        var sorted = values.Order().ToList();
        var index = (int)Math.Ceiling(p * sorted.Count) - 1;
        return sorted[Math.Clamp(index, 0, sorted.Count - 1)];
    }
}
