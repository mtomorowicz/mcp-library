using System.Net;
using System.Text.RegularExpressions;
using Library.Core.Abstractions;
using Library.Core.Model;
using Library.Infrastructure.Search;
using Library.Web.Reading;
using Microsoft.Extensions.DependencyInjection;

namespace Library.Web.Tests;

[Collection(SharedWeb.Name)]
public sealed partial class SearchAndReadTests(WebFixture web)
{
    [Theory]
    [InlineData("the mad tea party", null, null)]
    [InlineData("who is the square", "flatland", null)]
    [InlineData("the queen and the king", null, "classic-ai")]
    public async Task The_page_shows_what_the_search_service_returns(string query, string? book, string? tag)
    {
        var expected = await web.Factory.Services.GetRequiredService<SearchService>()
            .SearchWithBooksAsync(new SearchRequest(query, Books: book is not null ? [book] : tag is not null ? [WebFixture.Alice] : null), CancellationToken.None);

        var html = await PageAsync($"/search?q={Uri.EscapeDataString(query)}&book={book}&tag={tag}");

        expected.Hits.ShouldNotBeEmpty();
        HitLinks(html).ShouldBe(expected.Hits.Select(h => $"/books/{h.Book}/{h.Chapter}?chunk={h.ChunkOrdinal}#hit"));
        expected.Hits.ShouldAllBe(h => html.Contains($"<p class=\"facts\"><span>{h.Citation}</span>", StringComparison.Ordinal));
        MatchedBooks().Matches(html).Select(m => m.Groups[1].Value).ShouldBe(expected.BooksMatched.Select(b => b.Slug));
    }

    [Fact]
    public async Task Without_a_question_there_is_only_the_form()
    {
        var html = await PageAsync("/search");

        html.ShouldContain("name=\"q\"");
        HitLinks(html).ShouldBeEmpty();
        html.ShouldNotContain("Nothing found");
    }

    [Fact]
    public async Task Filters_that_exclude_each_other_say_so()
    {
        var html = await PageAsync("/search?q=rabbit&book=flatland&tag=classic-ai");

        html.ShouldContain("No book fits these filters.");
        HitLinks(html).ShouldBeEmpty();
    }

    [Fact]
    public async Task Without_the_model_server_the_exact_words_are_searched()
    {
        await using var factory = new WebFactory(web.ConnectionString, web.DataRoot, web.Models) { Embeddings = new NoEmbeddings() };
        using var browser = await factory.SignedInAsync();

        var html = WebUtility.HtmlDecode(await browser.GetStringAsync("/search?q=hookah"));

        html.ShouldContain("the exact words only");
        HitLinks(html).ShouldNotBeEmpty();
    }

    [Fact]
    public async Task Without_the_reranker_the_page_says_that_the_order_is_rougher()
    {
        await using var factory = new WebFactory(web.ConnectionString, web.DataRoot, web.Models) { Reranker = new NoReranker() };
        using var browser = await factory.SignedInAsync();

        var html = WebUtility.HtmlDecode(await browser.GetStringAsync("/search?q=hookah"));

        html.ShouldContain("The reranking model is not available");
        HitLinks(html).ShouldNotBeEmpty();

        using var usual = await web.Factory.SignedInAsync();
        WebUtility.HtmlDecode(await usual.GetStringAsync("/search?q=hookah")).ShouldNotContain("The reranking model is not available");
    }

    [Fact]
    public async Task A_hit_opens_its_chapter_with_the_passage_marked()
    {
        var search = await PageAsync("/search?q=" + Uri.EscapeDataString("hookah caterpillar mushroom"));
        var link = HitLinks(search)[0];
        var (chapter, chunk) = HitLink().Match(link) is { Success: true } m ? (int.Parse(m.Groups[2].Value), int.Parse(m.Groups[3].Value)) : throw new InvalidOperationException(link);
        var store = web.Factory.Services.GetRequiredService<ILibraryStore>();
        var expected = (await store.ReadChunksAsync(WebFixture.Alice, chapter, chunk, chunk, CancellationToken.None)).Single();

        var html = await PageAsync(link);

        link.ShouldStartWith($"/books/{WebFixture.Alice}/");
        // Alice numbers its chapters, so the page says which; Flatland's sections are named by the heading below alone.
        html.ShouldContain($"</a>, ch. {chapter}</p>");
        Crumb().Match(await PageAsync("/books/flatland/18")).Value.ShouldEndWith("</a></p>");
        html.ShouldContain($"<article class=\"text\" lang=\"en\">");
        html.Split("id=\"hit\"").Length.ShouldBe(2);
        var marked = html[html.IndexOf("id=\"hit\"", StringComparison.Ordinal)..];
        marked[(marked.IndexOf('>') + 1)..].ShouldStartWith(new string(expected.Content.TrimStart('#', ' ').TakeWhile(char.IsLetter).ToArray()));
    }

    [Fact]
    public async Task A_chapter_that_is_not_indexed_is_read_from_its_file_and_the_neighbours_are_linked()
    {
        var html = await PageAsync($"/books/{WebFixture.Alice}/0");

        html.ShouldContain("<article class=\"text\"");
        html.ShouldContain($"href=\"/books/{WebFixture.Alice}/1\" rel=\"next\"");
        html.ShouldNotContain("rel=\"prev\"");
    }

    [Theory]
    [InlineData("/books/flatland/99")]
    [InlineData("/books/no-such-book/1")]
    public async Task An_unknown_chapter_is_a_404(string path)
    {
        using var response = await web.Browser.GetAsync(path);

        response.StatusCode.ShouldBe(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task Tags_in_a_chapter_are_not_rendered()
    {
        await using var shelf = await web.CreateShelfAsync();
        var chapter = Directory.GetFiles(Path.Combine(shelf.DataRoot, "md", WebFixture.Alice), "00-*.md").Single();
        await File.AppendAllTextAsync(chapter, "\n\n<script>alert(1)</script>\n\n<img src=x onerror=alert(1)>\n");

        var html = await shelf.Browser.GetStringAsync($"/books/{WebFixture.Alice}/0");

        html.ShouldContain("&lt;script&gt;alert(1)&lt;/script&gt;");
        html.ShouldNotContain("<script>");
        html.ShouldNotContain("<img src=x");
    }

    [Fact]
    public async Task Images_are_served_from_the_assets_folder_and_nothing_else_is()
    {
        await using var shelf = await web.CreateShelfAsync();
        var md = Path.Combine(shelf.DataRoot, "md");
        var assets = Path.Combine(md, "flatland", "assets");
        Directory.CreateDirectory(Path.Combine(assets, "images"));
        await File.WriteAllBytesAsync(Path.Combine(assets, "images", "fig 1.png"), [1, 2, 3]);
        await File.WriteAllTextAsync(Path.Combine(assets, "page.html"), "<script>alert(1)</script>");
        await File.WriteAllTextAsync(Path.Combine(assets, "drawing.svg"), "<svg xmlns=\"http://www.w3.org/2000/svg\"/>");
        Directory.CreateDirectory(Path.Combine(md, "flatland", "assets-private"));
        await File.WriteAllBytesAsync(Path.Combine(md, "flatland", "assets-private", "x.png"), [1]);

        using var image = await shelf.Browser.GetAsync("/books/flatland/assets/images/fig%201.png");
        image.StatusCode.ShouldBe(HttpStatusCode.OK);
        image.Content.Headers.ContentType!.MediaType.ShouldBe("image/png");
        (await image.Content.ReadAsByteArrayAsync()).ShouldBe([1, 2, 3]);
        using var drawing = await shelf.Browser.GetAsync("/books/flatland/assets/drawing.svg");
        drawing.StatusCode.ShouldBe(HttpStatusCode.OK);
        drawing.Headers.GetValues("Content-Security-Policy").Single().ShouldContain("sandbox");

        foreach (var path in new[] { "page.html", "..%2fbook.json", "..%5cbook.json", "images", "no-such.png", "..%2fassets-private%2fx.png", "..%2f..%2fflatland%2fassets%2fimages%2ffig%201.png" })
        {
            using var refused = await shelf.Browser.GetAsync("/books/flatland/assets/" + path);
            refused.StatusCode.ShouldBe(HttpStatusCode.NotFound, path);
        }

        // Past the address parsing of the server, which already drops most of these.
        var files = shelf.Factory.Services.GetRequiredService<BookFiles>();
        files.FindAsset("flatland", "images/fig 1.png").ShouldNotBeNull();
        files.FindAsset("flatland", "../assets/images/fig 1.png").ShouldNotBeNull("this is the same file");
        files.FindAsset("flatland", Path.Combine(md, "flatland", "assets-private", "x.png")).ShouldBeNull();
        files.FindAsset("flatland", "../assets-private/x.png").ShouldBeNull();
        files.FindAsset("..", "images/fig 1.png").ShouldBeNull();
        files.FindAsset("alice/../flatland", "images/fig 1.png").ShouldBeNull();
        files.FindAsset("", "images/fig 1.png").ShouldBeNull();
    }

    [Theory]
    [InlineData("/books/flatland/2?chunk=abc")]
    [InlineData("/books/flatland/2?chunk=-1")]
    [InlineData("/books/flatland/2?chunk=99999999999999999999")]
    [InlineData("/books/flatland/2?chunk=1&chunk=2")]
    public async Task A_chapter_opens_without_a_mark_when_the_passage_in_the_address_is_no_number(string address)
    {
        await using var shelf = await web.CreateShelfAsync();

        using var response = await shelf.Browser.GetAsync(address);

        response.StatusCode.ShouldBe(HttpStatusCode.OK);
    }

    [Fact]
    public async Task Searches_and_opened_chapters_are_logged_apart_from_the_agents()
    {
        await using var shelf = await web.CreateShelfAsync();
        var log = shelf.Factory.Services.GetRequiredService<IUsageLog>();
        var since = DateTimeOffset.UtcNow.AddMinutes(-1);

        (await shelf.Browser.GetAsync("/search?q=a+mad+tea+party")).EnsureSuccessStatusCode();
        (await shelf.Browser.GetAsync("/books/flatland/2?chunk=1")).EnsureSuccessStatusCode();
        (await shelf.Browser.GetAsync("/search")).EnsureSuccessStatusCode();
        (await shelf.Browser.GetAsync("/books/flatland")).EnsureSuccessStatusCode();

        var agents = await log.ReportAsync(since, TimeSpan.FromMinutes(10), includeUi: false, CancellationToken.None);
        agents.Calls.ShouldBe(0);
        agents.TopQueries.ShouldBeEmpty();
        agents.Ui.ShouldBe(new UiUsage(1, 1));
        var candidate = (await log.CandidatesAsync(since, TimeSpan.FromMinutes(10), includeUi: true, CancellationToken.None)).Single();
        candidate.Query.ShouldBe("a mad tea party");
        candidate.Reads.ShouldBe([new CandidateRead("flatland", 2, 1)]);
        candidate.BooksMatched.ShouldNotBeEmpty();
    }

    private async Task<string> PageAsync(string path) => WebUtility.HtmlDecode(await web.Browser.GetStringAsync(path));

    private static List<string> HitLinks(string html) => HitLink().Matches(html).Select(m => m.Value).ToList();

    [GeneratedRegex(@"/books/([a-z0-9-]+)/(\d+)\?chunk=(\d+)#hit")]
    private static partial Regex HitLink();

    [GeneratedRegex("<p class=\"by crumb\">.*?</p>")]
    private static partial Regex Crumb();

    [GeneratedRegex("<a [^>]*data-book=\"([^\"]+)\"")]
    private static partial Regex MatchedBooks();

    private sealed class NoReranker : IRerankClient
    {
        public Task<IReadOnlyList<RerankScore>> RerankAsync(string query, IReadOnlyList<string> documents, CancellationToken cancellationToken) =>
            throw new HttpRequestException("connection refused");
    }

    private sealed class NoEmbeddings : IEmbeddingClient
    {
        public Task<IReadOnlyList<ReadOnlyMemory<float>>> EmbedAsync(IReadOnlyList<string> texts, CancellationToken cancellationToken) =>
            throw new HttpRequestException("connection refused");
    }
}
