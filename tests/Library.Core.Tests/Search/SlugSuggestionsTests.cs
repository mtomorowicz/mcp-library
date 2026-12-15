using Library.Core.Search;

namespace Library.Core.Tests.Search;

public sealed class SlugSuggestionsTests
{
    private static readonly string[] Known = ["ai-agents-in-action", "ai-as-a-service", "inside-ai", "flatland", "alice-s-adventures-in-wonderland"];

    [Fact]
    public void Substring_matches_come_first_then_edit_distance_and_at_most_three()
    {
        SlugSuggestions.Nearest("agents", Known).ShouldBe(["ai-agents-in-action", "flatland", "inside-ai"]);
        SlugSuggestions.Nearest("flatlnad", Known)[0].ShouldBe("flatland");
        SlugSuggestions.Nearest("AI", Known, count: 2).ShouldBe(["ai-agents-in-action", "ai-as-a-service"]);
        SlugSuggestions.Nearest("x", []).ShouldBeEmpty();
    }

    [Theory]
    [InlineData("kitten", "sitting", 3)]
    [InlineData("", "abc", 3)]
    [InlineData("same", "same", 0)]
    [InlineData("flaw", "lawn", 2)]
    public void Levenshtein_matches_textbook_values(string a, string b, int expected) =>
        SlugSuggestions.Levenshtein(a, b).ShouldBe(expected);
}
