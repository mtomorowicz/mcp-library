using Library.Core.Model;
using Library.Core.Tokenization;
using Library.Infrastructure.Indexing;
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
            Book("sharp", "C# in Depth", ["csharp", "dotnet"], indexed: true),
            Book("odd", "Tagged Outside the Vocabulary", ["knitting"], indexed: true),
            Book("draft", "Not Yet Indexed", ["mlops"], indexed: false),
        ], Vocabulary);

        text.ShouldStartWith("A private library of 4 technical books. AI (2 books): agents, rag. Software (1 book): csharp, dotnet. Other (1 book): knitting. ");
        text.ShouldNotContain("Zebra Patterns");
        text.ShouldNotContain("Not Yet Indexed");
        text.ShouldNotContain("mlops");
        text.ShouldContain("For conceptual questions on these subjects call search_library first; for current facts, versions and news use the web.");
        text.ShouldContain("cite as 'Title, ch. N › heading'");
        text.ShouldContain("library://index/{slug}");
    }

    [Fact]
    public void Says_so_when_nothing_is_indexed_yet_or_no_book_is_tagged()
    {
        ShelfInstructions.Render([], Vocabulary).ShouldContain("nothing is indexed yet");
        ShelfInstructions.Render([], Vocabulary).ShouldContain("search_library");

        var untagged = ShelfInstructions.Render([Book("a", "A", [], indexed: true)], Vocabulary);
        untagged.ShouldStartWith("A private library of 1 technical book; subjects are not catalogued yet");
        untagged.ShouldContain("library://index");
    }

    [Fact]
    public void A_large_fully_tagged_shelf_stays_under_the_token_budget()
    {
        var tags = Vocabulary.Tags.Select(t => t.Tag).ToList();
        tags.Count.ShouldBeGreaterThanOrEqualTo(40);
        Vocabulary.Groups.ShouldBe(["AI", "Software"]);
        var books = Enumerable.Range(1, 120)
            .Select(i => Book($"b{i}", $"Book {i:D3}", [tags[i % tags.Count], tags[(i * 7) % tags.Count]], indexed: true))
            .ToList();

        var text = ShelfInstructions.Render(books, Vocabulary);

        text.ShouldStartWith("A private library of 120 technical books. AI (");
        text.ShouldContain(". Software (");
        tags.ShouldAllBe(t => text.Contains(t, StringComparison.Ordinal));
        new BgeM3TokenCounter().Count(text).ShouldBeLessThanOrEqualTo(ShelfInstructions.MaxTokens);
    }

    private static TagVocabulary Vocabulary { get; } = TagVocabulary.Load(Path.Combine(AppContext.BaseDirectory, "config", "tags.json"));

    private static Book Book(string slug, string title, string[] tags, bool indexed) =>
        new(1, slug, title, [], 2020, "en", "sha", indexed ? "bge-m3" : null, indexed ? 2 : null, indexed ? DateTimeOffset.UtcNow : null) { Tags = tags };
}
