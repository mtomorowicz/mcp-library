using Library.Core.Model;
using Library.Mcp.Hosting;

namespace Library.Mcp.Tests.Hosting;

public sealed class ShelfInstructionsTests
{
    [Fact]
    public void Lists_indexed_books_with_authors_and_year_and_tells_the_model_to_search_the_library_before_the_web()
    {
        var text = ShelfInstructions.Render(
        [
            Book("zebra", "Zebra Patterns", ["Ann Author"], 2021, indexed: true),
            Book("agents", "AI Agents in Action", ["Bob Builder", "Cy Coder"], 2025, indexed: true),
            Book("draft", "Not Yet Indexed", [], null, indexed: false),
        ]);

        text.ShouldStartWith("A private library of 2 technical books: \"AI Agents in Action\" by Bob Builder, Cy Coder (2025); \"Zebra Patterns\" by Ann Author (2021).");
        text.ShouldNotContain("Not Yet Indexed");
        text.ShouldContain("call search_library before searching the web");
        text.ShouldContain("cite as 'Title, ch. N › heading'");
    }

    [Fact]
    public void Says_so_when_nothing_is_indexed_yet()
    {
        var text = ShelfInstructions.Render([]);

        text.ShouldContain("nothing is indexed yet");
        text.ShouldContain("search_library");
    }

    [Fact]
    public void A_large_shelf_names_the_first_titles_and_counts_the_rest()
    {
        var books = Enumerable.Range(1, ShelfInstructions.MaxListed + 7)
            .Select(i => Book($"b{i}", $"Book {i:D3}", [], 2020, indexed: true))
            .ToList();

        var text = ShelfInstructions.Render(books);

        text.ShouldStartWith($"A private library of {books.Count} technical books: \"Book 001\" (2020);");
        text.ShouldContain($"\"Book {ShelfInstructions.MaxListed:D3}\" (2020); and 7 more (list_books names them all).");
        text.ShouldNotContain($"Book {ShelfInstructions.MaxListed + 1:D3}");
    }

    private static Book Book(string slug, string title, string[] authors, int? year, bool indexed) =>
        new(1, slug, title, authors, year, "en", "sha", indexed ? "bge-m3" : null, indexed ? 2 : null, indexed ? DateTimeOffset.UtcNow : null);
}
