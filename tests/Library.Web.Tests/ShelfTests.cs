using System.Net;
using System.Net.Http.Json;
using Library.Core.Model;
using Library.Infrastructure.Indexing;
using Library.Web.Hosting;
using Library.Web.Reading;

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
        html.ShouldContain("data-size=\"14 chapters · ");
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
        html.ShouldContain("A girl follows a rabbit.");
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

    /// <summary>Single letters do something, and speech input can type them by accident, so there must be a way to turn them off.</summary>
    [Fact]
    public async Task Every_page_names_its_keys_and_can_turn_them_off()
    {
        (await PageAsync("/status")).ShouldContain("<button type=\"button\" class=\"quiet\" data-keys>turn off</button>");
    }

    /// <summary>chips.js draws the books from this, each in its place on the shelf.</summary>
    [Fact]
    public async Task The_chapters_of_every_book_are_there_to_be_drawn()
    {
        var dies = (await web.Browser.GetFromJsonAsync<List<Die>>(DieEndpoint.Path))!;

        dies.Select(d => d.Book).ShouldBe(["alice-s-adventures-in-wonderland", "flatland"]);
        dies[0].Chapters.Count.ShouldBe(14);
        dies[0].Chapters.Select(c => c[0]).ShouldBeInOrder();
        dies[0].Chapters.ShouldAllBe(c => c.Length == 3 && c[1] > 0);
        dies[0].Chapters.Select(c => c[2]).ShouldBe([0, .. Enumerable.Repeat(1, 12), 0]);
    }

    [Fact]
    public async Task A_stranger_learns_nothing_about_the_shelf_from_it()
    {
        using var browser = web.Factory.CreateBrowser();
        using var response = await browser.GetAsync(DieEndpoint.Path);
        response.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        (await browser.GetStringAsync("/login")).ShouldContain("<chip-package data-pattern");
    }

    private async Task<string> PageAsync(string path) => WebUtility.HtmlDecode(await web.Browser.GetStringAsync(path));
}
