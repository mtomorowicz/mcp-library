using System.Net;
using System.Xml.Linq;
using Library.Web.Reading;

namespace Library.Web.Tests;

[Collection(SharedWeb.Name)]
public sealed class CoverTests(WebFixture web) : IAsyncLifetime
{
    private const string Drawn = "<svg viewBox=\"0 0 300 400\"";
    private const string AliceCover = $"/books/{WebFixture.Alice}/cover";

    private Shelf shelf = null!;

    private string AliceSource => Path.Combine(shelf.DataRoot, "raw", "alice-in-wonderland.epub");

    public async Task InitializeAsync()
    {
        shelf = await web.CreateShelfAsync();
        Directory.CreateDirectory(Path.GetDirectoryName(AliceSource)!);
    }

    public Task DisposeAsync() => shelf.DisposeAsync().AsTask();

    [Fact]
    public async Task A_book_wears_the_cover_of_its_file_and_a_drawn_one_without_it()
    {
        var page = await shelf.Browser.GetStringAsync($"/books/{WebFixture.Alice}");
        page.ShouldContain(Drawn);
        page.ShouldNotContain("<img src=\"/books/");

        File.Copy(Path.Combine(Fixtures.Root, "epub", "alice-in-wonderland.epub"), AliceSource);

        page = await shelf.Browser.GetStringAsync($"/books/{WebFixture.Alice}");
        page.ShouldContain($"<img src=\"{AliceCover}?v=");
        page.ShouldNotContain(Drawn);
        using var cover = await shelf.Browser.GetAsync(AliceCover);
        cover.StatusCode.ShouldBe(HttpStatusCode.OK);
        cover.Content.Headers.ContentType!.MediaType.ShouldBe("image/jpeg");
        cover.Headers.CacheControl!.ToString().ShouldBe("max-age=2592000, private");

        File.Delete(AliceSource);
        (await shelf.Browser.GetStringAsync($"/books/{WebFixture.Alice}")).ShouldContain(Drawn);
    }

    [Theory]
    [InlineData("/books/flatland/cover")]
    [InlineData("/books/no-such-book/cover")]
    [InlineData("/books/..%2F..%2Fraw/cover")]
    public async Task No_cover_is_a_404(string path)
    {
        using var response = await shelf.Browser.GetAsync(path);
        response.StatusCode.ShouldBe(HttpStatusCode.NotFound);
    }

    /// <summary>The manifest lies in a folder that other tools write to as well.</summary>
    [Fact]
    public async Task A_manifest_cannot_point_out_of_the_folder()
    {
        File.Copy(Path.Combine(Fixtures.Root, "epub", "alice-in-wonderland.epub"), Path.Combine(shelf.DataRoot, "outside.epub"));
        var manifest = Path.Combine(shelf.DataRoot, "md", WebFixture.Alice, "book.json");
        await File.WriteAllTextAsync(manifest, (await File.ReadAllTextAsync(manifest)).Replace("alice-in-wonderland.epub", "../outside.epub", StringComparison.Ordinal));

        using var response = await shelf.Browser.GetAsync(AliceCover);
        response.StatusCode.ShouldBe(HttpStatusCode.NotFound);
    }

    [Fact]
    public void A_drawn_cover_is_the_same_every_time_and_fits_the_policy()
    {
        var all = Enumerable.Range(0, 400).Select(i => DrawnCover.Svg($"book-{i}")).ToList();

        DrawnCover.Svg("book-7").ShouldBe(all[7]);
        all.Distinct().Count().ShouldBe(all.Count);
        foreach (var svg in all)
        {
            XDocument.Parse(svg).Descendants().Attributes("style").ShouldBeEmpty();
        }
    }
}
