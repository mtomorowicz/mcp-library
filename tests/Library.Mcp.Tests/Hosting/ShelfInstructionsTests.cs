using Library.Core.Model;
using Library.Core.Tokenization;
using Library.Mcp.Hosting;

namespace Library.Mcp.Tests.Hosting;

public sealed class ShelfInstructionsTests
{
    [Fact]
    public void Names_the_subjects_with_counts_not_the_titles_and_tells_the_model_to_search_the_library_before_the_web()
    {
        var text = ShelfInstructions.Render(
        [
            Book("zebra", "Zebra Patterns", ["agents", "rag"], indexed: true),
            Book("agents", "AI Agents in Action", ["agents"], indexed: true),
            Book("draft", "Not Yet Indexed", ["mlops"], indexed: false),
        ]);

        text.ShouldStartWith("A private library of 2 technical books on: agents (2), rag (1). ");
        text.ShouldNotContain("Zebra Patterns");
        text.ShouldNotContain("Not Yet Indexed");
        text.ShouldNotContain("mlops");
        text.ShouldContain("call search_library before searching the web");
        text.ShouldContain("cite as 'Title, ch. N › heading'");
        text.ShouldContain("library://index/{slug}");
    }

    [Fact]
    public void Says_so_when_nothing_is_indexed_yet_or_no_book_is_tagged()
    {
        ShelfInstructions.Render([]).ShouldContain("nothing is indexed yet");
        ShelfInstructions.Render([]).ShouldContain("search_library");

        var untagged = ShelfInstructions.Render([Book("a", "A", [], indexed: true)]);
        untagged.ShouldStartWith("A private library of 1 technical book; subjects are not catalogued yet");
        untagged.ShouldContain("library://index");
    }

    [Fact]
    public void A_large_fully_tagged_shelf_stays_under_the_token_budget()
    {
        var tags = System.Text.Json.JsonDocument.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "config", "tags.json")))
            .RootElement.EnumerateArray().Select(t => t.GetProperty("tag").GetString()!).ToList();
        tags.Count.ShouldBeGreaterThanOrEqualTo(20);
        var books = Enumerable.Range(1, 120)
            .Select(i => Book($"b{i}", $"Book {i:D3}", [tags[i % tags.Count], tags[(i * 7) % tags.Count]], indexed: true))
            .ToList();

        var text = ShelfInstructions.Render(books);

        text.ShouldStartWith("A private library of 120 technical books on: ");
        tags.ShouldAllBe(t => text.Contains(t + " (", StringComparison.Ordinal));
        new BgeM3TokenCounter().Count(text).ShouldBeLessThanOrEqualTo(ShelfInstructions.MaxTokens);
    }

    private static Book Book(string slug, string title, string[] tags, bool indexed) =>
        new(1, slug, title, [], 2020, "en", "sha", indexed ? "bge-m3" : null, indexed ? 2 : null, indexed ? DateTimeOffset.UtcNow : null) { Tags = tags };
}
