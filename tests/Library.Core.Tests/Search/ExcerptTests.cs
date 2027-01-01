using Library.Core.Search;

namespace Library.Core.Tests.Search;

public sealed class ExcerptTests
{
    [Fact]
    public void Short_text_is_returned_trimmed_and_unchanged()
    {
        Excerpt.Of("  hello world \n", 100).ShouldBe("hello world");
    }

    [Fact]
    public void Long_text_is_cut_at_a_word_boundary_within_the_budget_and_ends_with_an_ellipsis()
    {
        var text = string.Join(' ', Enumerable.Range(0, 100).Select(i => $"word{i}"));
        var excerpt = Excerpt.Of(text, 50);

        excerpt.Length.ShouldBeLessThanOrEqualTo(50);
        excerpt.ShouldEndWith(Excerpt.Ellipsis);
        excerpt[..^1].TrimEnd().ShouldNotEndWith("wor");
        text.ShouldStartWith(excerpt[..^1]);
    }

    [Fact]
    public void Unbroken_text_is_cut_hard_rather_than_shrinking_below_sixty_percent()
    {
        var excerpt = Excerpt.Of(new string('x', 500), 100);
        excerpt.Length.ShouldBe(100);
        excerpt.ShouldEndWith(Excerpt.Ellipsis);
    }

    private static readonly string Filler = string.Join(' ', Enumerable.Repeat("The harbour was quiet that morning and nothing moved.", 12));

    [Fact]
    public void The_excerpt_is_the_part_where_the_words_of_the_query_stand()
    {
        var text = Filler + "\n\nA write-ahead log records every change before it reaches the data files, so a crash loses nothing.\n\n" + Filler;

        var excerpt = Excerpt.Around(text, "How does the write-ahead log survive a crash?", 300);

        excerpt.Length.ShouldBeLessThanOrEqualTo(300);
        excerpt.ShouldStartWith(Excerpt.Ellipsis + "\nA write-ahead log records");
        excerpt.ShouldContain("a crash loses nothing");
        excerpt.ShouldEndWith(Excerpt.Ellipsis);
    }

    [Fact]
    public void The_start_is_kept_when_it_holds_as_many_of_the_words_and_when_the_query_has_none()
    {
        var text = "A write-ahead log records every change. " + Filler + " The log is written again here.";

        Excerpt.Around(text, "write-ahead log", 200).ShouldBe(Excerpt.Of(text, 200));
        Excerpt.Around(text, "∀ x ∈ S : x' = x + 1", 200).ShouldBe(Excerpt.Of(text, 200));
        Excerpt.Around("  short text \n", "text", 100).ShouldBe("short text");
    }

    [Fact]
    public void A_word_of_the_query_is_found_in_its_other_forms_and_only_at_the_start_of_a_word()
    {
        var text = Filler + " Nothing is unembedded here. " + Filler + "\nEach chunk is embedded once and its embedding is stored.";

        var excerpt = Excerpt.Around(text, "embeddings", 160);

        excerpt.ShouldStartWith(Excerpt.Ellipsis + "\nEach chunk is embedded once");
    }

    [Fact]
    public void An_excerpt_that_begins_inside_a_code_block_opens_the_block_again()
    {
        var text = Filler + "\n\n```tla\n" + string.Join('\n', Enumerable.Range(0, 30).Select(i => $"Step{i} == x' = x + {i}")) + "\nInvariant == x >= 0\n```\n\nAfter the block.";

        var excerpt = Excerpt.Around(text, "Invariant", 200);

        excerpt.ShouldStartWith(Excerpt.Ellipsis + "\n```\n");
        excerpt.ShouldContain("Invariant == x >= 0");
        excerpt.Length.ShouldBeLessThanOrEqualTo(200);
    }

    [Fact]
    public void A_block_is_opened_again_with_the_fence_that_holds_it_and_a_fence_the_code_shows_opens_nothing()
    {
        // A tilde block that shows a backtick fence, as a page about Markdown does.
        var code = string.Join('\n', Enumerable.Range(0, 30).Select(i => $"line {i} of the listing"));
        var text = Filler + "\n\n~~~~markdown\n```\n" + code + "\nthe marker line\n```\n~~~~\n\nAfter the block.";

        Excerpt.Around(text, "marker", 200).ShouldStartWith(Excerpt.Ellipsis + "\n~~~~\n");

        // The block is closed before the words of the query: nothing is opened.
        var after = Filler + "\n\n```\nx = 1\n```\n\n" + Filler + "\nThe marker stands in prose here.";
        Excerpt.Around(after, "marker", 200).ShouldStartWith(Excerpt.Ellipsis + "\nThe marker stands");
    }

    [Fact]
    public void An_excerpt_that_begins_inside_a_displayed_formula_opens_the_formula_again()
    {
        var formula = string.Join('\n', Enumerable.Range(0, 30).Select(i => $"x_{{{i}}} &= y_{{{i}}} + {i} \\\\"));
        var text = Filler + "\n\n$$\n" + formula + "\n\\text{converges} &= 1\n$$\n\nAfter the formula, with $$ a = b $$ on one line.";

        var excerpt = Excerpt.Around(text, "converges", 200);

        excerpt.ShouldStartWith(Excerpt.Ellipsis + "\n$$\n");
        excerpt.ShouldContain("converges");
        excerpt.Length.ShouldBeLessThanOrEqualTo(200);
    }

    [Fact]
    public void A_heading_or_a_list_item_the_excerpt_begins_with_stays_at_the_start_of_a_line()
    {
        var text = Filler + "\n\n## Write-ahead logging\n\n" + Filler + Filler;

        Excerpt.Around(text, "logging", 200).ShouldStartWith(Excerpt.Ellipsis + "\n## Write-ahead logging");

        var list = Filler + "\n\n- a checkpoint bounds recovery time\n- " + Filler + Filler;
        Excerpt.Around(list, "checkpoint", 200).ShouldStartWith(Excerpt.Ellipsis + "\n- a checkpoint");
    }

    [Theory]
    [InlineData(10)]
    [InlineData(11)]
    [InlineData(51)]
    [InlineData(200)]
    [InlineData(1_200)]
    public void An_excerpt_is_never_longer_than_asked_for(int maxChars)
    {
        var code = string.Join('\n', Enumerable.Range(0, 80).Select(i => $"Step{i} == x' = x + {i}"));
        string[] texts =
        [
            Filler + Filler + " The checkpoint is written here. " + Filler + Filler,
            Filler + "\n\n``````tla\n" + code + "\ncheckpoint == TRUE\n``````\n\n" + Filler,
            Filler + "\n\n$$\n" + code + "\ncheckpoint\n$$\n\n" + Filler,
            Filler + "\ncheckpoint\n" + Filler + Filler,
            new string('a', 3_000) + " checkpoint " + new string('b', 3_000),
        ];

        foreach (var text in texts)
        {
            Excerpt.Around(text, "where is the checkpoint written", maxChars).Length.ShouldBeLessThanOrEqualTo(maxChars);
        }
    }
}
