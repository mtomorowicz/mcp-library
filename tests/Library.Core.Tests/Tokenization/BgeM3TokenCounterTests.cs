using Library.Core.Tokenization;

namespace Library.Core.Tests.Tokenization;

public sealed class BgeM3TokenCounterTests
{
    private readonly BgeM3TokenCounter counter = new();

    // Expected values were read from TEI 86-1.9 /tokenize (add_special_tokens = true) serving BAAI/bge-m3 on Dec 15, 2026.
    [Theory]
    [InlineData("Feature stores decouple feature computation from model serving.", 16)]
    [InlineData("## Reciprocal rank fusion\n\nRRF assigns each document a score of 1/(k + rank) summed over rankers, with k = 60 by default.\n\n```csharp\nvar score = lists.Sum(l => 1.0 / (60 + l.RankOf(id)));\n```", 68)]
    [InlineData("Systemy uczenia maszynowego wymagają monitorowania dryfu danych oraz jakości predykcji w czasie rzeczywistym.", 25)]
    public void Matches_tei_tokenize_counts(string text, int expected)
    {
        counter.Count(text).ShouldBe(expected);
    }

    [Fact]
    public void Long_text_matches_tei_tokenize_count()
    {
        var text = string.Join(" ", Enumerable.Repeat(
            "The two-tower model encodes queries and items separately so retrieval can use approximate nearest neighbour search over precomputed item vectors.", 40));

        counter.Count(text).ShouldBe(1522);
    }

    [Fact]
    public void Empty_text_counts_zero()
    {
        // The tokenizer skips the specials for empty input; zero is also what the chunker wants for an empty section.
        counter.Count(string.Empty).ShouldBe(0);
    }
}
