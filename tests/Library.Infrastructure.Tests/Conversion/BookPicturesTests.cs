using Library.Infrastructure.Conversion.Epub;

namespace Library.Infrastructure.Tests.Conversion;

public sealed class BookPicturesTests : IDisposable
{
    private const string Gif = "R0lGODlhAQABAIAAAAAAAP///yH5BAEAAAAALAAAAAABAAEAAAICRAEAOw==";
    private readonly string root = Directory.CreateTempSubdirectory("book-pictures-").FullName;

    [Fact]
    public void A_picture_written_into_the_text_becomes_a_file_named_by_its_content()
    {
        var pictures = new BookPictures(root);

        var text = pictures.Settle($"Before ![a \\] dot](data:image/gif;base64,{Gif}) and again ![](data:image/gif;base64,{Gif} \"title\") after.");

        var file = Directory.GetFiles(Path.Combine(root, "assets")).ShouldHaveSingleItem();
        Path.GetExtension(file).ShouldBe(".gif");
        File.ReadAllBytes(file).ShouldBe(Convert.FromBase64String(Gif));
        text.ShouldBe($"Before ![a \\] dot](assets/{Path.GetFileName(file)}) and again ![](assets/{Path.GetFileName(file)}) after.");
    }

    [Fact]
    public void A_drawing_written_as_text_is_a_file_too()
    {
        var text = new BookPictures(root).Settle("![](data:image/svg+xml,%3Csvg%20xmlns='http://www.w3.org/2000/svg'/%3E)");

        var file = Directory.GetFiles(Path.Combine(root, "assets"), "*.svg").ShouldHaveSingleItem();
        File.ReadAllText(file).ShouldBe("<svg xmlns='http://www.w3.org/2000/svg'/>");
        text.ShouldBe($"![](assets/{Path.GetFileName(file)})");
    }

    [Theory]
    [InlineData("![a chart]()", "a chart")]
    [InlineData("see ![a chart](http://tracker.example/p.png) here", "see a chart here")]
    [InlineData("![a chart](http://tracker.example/p.png \"a\"b\") and (this \"stays\")", "a chart and (this \"stays\")")]
    [InlineData("![x](../../outside.png)", "x")]
    [InlineData("![page](data:text/html;base64,PGI+eDwvYj4=)", "page")]
    [InlineData("![broken](data:image/png;base64,***)", "broken")]
    [InlineData("![empty](data:image/png;base64,)", "empty")]
    public void What_is_not_a_picture_of_the_book_gives_way_to_its_description(string markdown, string expected)
    {
        new BookPictures(root).Settle(markdown).ShouldBe(expected);

        Directory.Exists(Path.Combine(root, "assets")).ShouldBeFalse();
    }

    [Theory]
    [InlineData("![kept](assets/0123abcd.png)")]
    [InlineData("A [link](http://example.org/) is no picture.")]
    [InlineData("```\n![in code](http://example.org/x.png)\n```")]
    public void The_rest_stays_as_written(string markdown)
    {
        new BookPictures(root).Settle(markdown).ShouldBe(markdown);
    }

    [Theory]
    [InlineData("fig.PNG", ".png")]
    [InlineData("photo.jpeg", ".jpg")]
    [InlineData("drawing.svg", ".svg")]
    [InlineData("notes.txt", null)]
    [InlineData("page.xhtml", null)]
    [InlineData("no-extension", null)]
    public void Only_a_file_named_as_a_picture_is_copied(string name, string? extension)
    {
        var file = Path.Combine(root, name);
        File.WriteAllText(file, "content");

        var link = new BookPictures(Path.Combine(root, "book")).Copy(file);

        (link is null ? null : Path.GetExtension(link)).ShouldBe(extension);
        if (link is not null)
        {
            File.ReadAllText(Path.Combine(root, "book", link)).ShouldBe("content");
        }
    }

    public void Dispose() => Directory.Delete(root, recursive: true);
}
