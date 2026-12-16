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

    private static Book Book(string slug, string title, string[] authors, int? year, bool indexed) =>
        new(1, slug, title, authors, year, "en", "sha", indexed ? "bge-m3" : null, indexed ? 2 : null, indexed ? DateTimeOffset.UtcNow : null);
}
