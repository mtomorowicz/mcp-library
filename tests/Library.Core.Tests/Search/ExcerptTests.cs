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
}
