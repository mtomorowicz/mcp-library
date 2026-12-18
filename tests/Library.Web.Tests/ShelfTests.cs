using System.Net;
using Library.Core.Model;
using Library.Infrastructure.Indexing;
using Library.Web.Hosting;

namespace Library.Web.Tests;

[Collection(SharedWeb.Name)]
public sealed class ShelfTests(WebFixture web)
{
    [Fact]
    public async Task The_shelf_lists_what_the_database_holds()
    {
        var html = await PageAsync("/");

        html.ShouldContain("2 books");
        html.ShouldContain("<a href=\"/books/flatland\">");
        html.ShouldContain("<a href=\"/books/alice-s-adventures-in-wonderland\">");
        html.ShouldContain("Lewis Carroll");
        html.ShouldContain("A girl follows a rabbit.");
        html.ShouldContain("13 chapters");
        html.ShouldContain("<optgroup label=");
    }

    [Theory]
    [InlineData("/?q=carroll", "alice-s-adventures-in-wonderland", "flatland")]
    [InlineData("/?q=FLAT", "flatland", "alice-s-adventures-in-wonderland")]
    [InlineData("/?tag=classic-ai", "alice-s-adventures-in-wonderland", "flatland")]
    public async Task The_shelf_filters_by_text_and_by_tag(string path, string shown, string hidden)
    {
        var html = await PageAsync(path);

        html.ShouldContain($"href=\"/books/{shown}\"");
        html.ShouldNotContain($"href=\"/books/{hidden}\"");
        html.ShouldContain("1 of 2 books");
    }

    [Fact]
    public async Task A_book_page_has_its_chapters_and_their_summaries()
    {
        const string slug = WebFixture.Alice;
        var toc = new[] { new TocEntry(1, "CHAPTER I. Down the Rabbit-Hole", 10, 1, false) };
        var book = new Book(1, slug, "Alice", [], null, "en", "", null, null, null);
        var page = Path.Combine(web.DataRoot, "index", "books", slug + ".md");
        Directory.CreateDirectory(Path.GetDirectoryName(page)!);
        await File.WriteAllTextAsync(page, BookPage.Render(book, null, toc, new Dictionary<int, string> { [1] = "She falls — slowly." }));

        var html = await PageAsync("/books/" + slug);

        html.ShouldContain("CHAPTER I. Down the Rabbit-Hole");
        html.ShouldContain("<p>She falls — slowly.</p>");
        html.ShouldContain("CHAPTER XII.");
    }

    [Fact]
    public async Task An_unknown_book_is_a_404_with_a_page()
    {
        using var response = await web.Browser.GetAsync("/books/no-such-book");

        response.StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await response.Content.ReadAsStringAsync()).ShouldContain("There is nothing at this address.");
    }

    [Theory]
    [InlineData("/")]
    [InlineData("/status")]
    [InlineData("/login")]
    [InlineData("/no-such-page")]
    [InlineData("/add")]
    [InlineData("/search?q=rabbit")]
    [InlineData("/books/flatland/2?chunk=1")]
    public async Task Every_page_carries_the_policy_and_nothing_that_breaks_it(string path)
    {
        using var response = await web.Browser.GetAsync(path);

        response.Headers.GetValues("Content-Security-Policy").ShouldBe([SecurityHeadersMiddleware.Policy]);
        response.Headers.GetValues("X-Content-Type-Options").ShouldBe(["nosniff"]);
        var html = await response.Content.ReadAsStringAsync();
        html.ShouldNotContain("<style");
        html.ShouldNotContain(" style=\"");
        html.ShouldNotContain("<script>");
        html.ShouldNotContain(" onclick=");
    }

    [Fact]
    public async Task Every_page_offers_the_themes_and_marks_the_chosen_one()
    {
        var html = await PageAsync("/status");

        foreach (var theme in Theme.All)
        {
            html.ShouldContain($"data-theme-set=\"{theme.Key}\" aria-pressed=\"{(theme.Key == "dark" ? "true" : "false")}\"");
        }
    }

    private async Task<string> PageAsync(string path) => WebUtility.HtmlDecode(await web.Browser.GetStringAsync(path));
}
