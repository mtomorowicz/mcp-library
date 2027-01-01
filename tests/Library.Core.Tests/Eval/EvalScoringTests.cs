using Library.Core.Eval;
using Library.Core.Model;

namespace Library.Core.Tests.Eval;

public sealed class EvalScoringTests
{
    private static SearchHit Hit(string book, int chapter, double score = 0.5) => new(book, book, chapter, "h", 0, score, "…", book);

    [Fact]
    public void Rank_counts_raw_hits_while_book_and_chapter_ranks_count_distinct_entries()
    {
        var query = new EvalQuery("q1", "x", null, [new EvalTarget("b", 4)], []);
        var hits = new[] { Hit("a", 1), Hit("a", 2), Hit("b", 9), Hit("b", 9), Hit("b", 4), Hit("c", 1) };

        var outcome = EvalScoring.Score(query, hits, 12);

        outcome.Rank.ShouldBe(5);
        outcome.BookRank.ShouldBe(2);
        outcome.ChapterRankInBook.ShouldBe(2);
        outcome.LatencyMs.ShouldBe(12);
    }

    [Fact]
    public void A_query_with_books_but_no_accept_counts_any_chapter_of_those_books()
    {
        var query = new EvalQuery("q2", "x", ["b"], [], []);
        EvalScoring.Score(query, [Hit("a", 1), Hit("B", 7)], 1).Rank.ShouldBe(2);
        EvalScoring.Score(query, [Hit("a", 1)], 1).Rank.ShouldBeNull();
    }

    [Fact]
    public void Summary_aggregates_hit_rate_mrr_and_latency_percentiles()
    {
        var outcomes = new[]
        {
            new QueryOutcome("1", 1, 1, 1, 10),
            new QueryOutcome("2", 2, 1, 2, 20),
            new QueryOutcome("3", 4, 2, 1, 30),
            new QueryOutcome("4", null, null, null, 400),
        };

        var summary = EvalScoring.Summarise("m", outcomes);

        summary.HitAt3.ShouldBe(2);
        summary.HitAt3Rate.ShouldBe(0.5);
        summary.Mrr.ShouldBe((1 + 0.5 + 0.25 + 0) / 4, 1e-9);
        summary.BookInTop3.ShouldBe(3);
        summary.ChapterInTop3WithinBook.ShouldBe(3);
        summary.P50Ms.ShouldBe(20);
        summary.P95Ms.ShouldBe(400);
    }

    [Fact]
    public void Gate_passes_only_when_hit_rate_and_latency_are_both_inside_the_limits()
    {
        EvalGate.Check(new ModeSummary("hybrid+rerank", 20, 17, 0.9, 20, 20, 100, 400)).Passed.ShouldBeTrue();
        EvalGate.Check(new ModeSummary("hybrid+rerank", 20, 16, 0.9, 20, 20, 100, 200)).Passed.ShouldBeFalse();
        var slow = EvalGate.Check(new ModeSummary("hybrid+rerank", 20, 20, 1, 20, 20, 100, 401));
        slow.Passed.ShouldBeFalse();
        slow.Checks[1].ShouldContain("> 400");
    }

    [Fact]
    public void Query_set_parses_the_schema_and_rejects_entries_without_a_target()
    {
        var queries = EvalQuerySet.Parse("""
            [
              { "id": "q001", "query": "what is HyDE", "books": null, "accept": [ { "book": "a", "chapter": 9 } ], "tags": ["rag"] },
              { "id": "q002", "query": "anything in b", "books": ["b"], "accept": [] }
            ]
            """);
        queries.Count.ShouldBe(2);
        queries[0].Accept.Single().ShouldBe(new EvalTarget("a", 9));
        queries[0].Tags.ShouldBe(["rag"]);
        queries[1].Books.ShouldBe(["b"]);
        queries[1].Tags.ShouldBeEmpty();

        Should.Throw<FormatException>(() => EvalQuerySet.Parse("""[ { "id": "q1", "query": "x" } ]""")).Message.ShouldContain("q1 needs books or accept");
        Should.Throw<FormatException>(() => EvalQuerySet.Parse("""[ { "id": "q1", "query": "x", "books": ["a"] }, { "id": "q1", "query": "y", "books": ["a"] } ]""")).Message.ShouldContain("duplicate");
        Should.Throw<FormatException>(() => EvalQuerySet.Parse("""[ { "query": "x", "books": ["a"] } ]""")).Message.ShouldContain("no id");
        Should.Throw<FormatException>(() => EvalQuerySet.Parse("[]")).Message.ShouldContain("empty");
        Should.Throw<FormatException>(() => EvalQuerySet.Parse("not json"));
    }
}
