using System.Text;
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
    [InlineData("A [link](http://example.org/) is no picture.")]
    [InlineData("```\n![in code](http://example.org/x.png)\n```")]
    [InlineData("Write `![logo](logo.png)` in the README, or ``![badge](https://example.org/x.svg)``.")]
    [InlineData("`![drawn](data:image/png;base64,iVBORw0KGgo=)`")]
    [InlineData("- a\n  - b\n\n    ```\n    x = 1\n    ![in code](http://example.org/x.png)\n    ```")]
    [InlineData("1. ```\n   ![in code](http://example.org/x.png)\n   ```")]
    [InlineData("> ```\n> ![in code](http://example.org/x.png)\n> ```")]
    [InlineData("A path C:\\\\`![x](y.png)` in code behind a backslash that is itself escaped.")]
    [InlineData("Escaped: \\![not a picture](http://example.org/x.png) is text.")]
    [InlineData("```js\n/**\n * ```js\n * ![in code](http://example.org/x.png)\n * ```\n */\n```")]
    public void The_rest_stays_as_written(string markdown)
    {
        new BookPictures(root).Settle(markdown).ShouldBe(markdown);
    }

    [Theory]
    [InlineData("![a](http://e.example/x.png \"a `b` c\") tail", "a tail")]
    [InlineData("![d](x.png \"\") ![e](http://evil.example/smuggled.png \"`a`\")", "d e")]
    [InlineData("`code` ![a](http://e.example/x.png) `more` ![b](http://e.example/y.png \"t\")", "`code` a `more` b")]
    [InlineData("an unclosed ` tick and ![a](http://e.example/x.png)", "an unclosed ` tick and a")]
    [InlineData("![with \\] bracket](http://e.example/x.png)", "with \\] bracket")]
    [InlineData("![a ![b](http://e.example/x.png)", "a ![b")]
    public void A_picture_is_read_whole_with_its_title_and_code_beside_it_stays(string markdown, string expected)
    {
        new BookPictures(root).Settle(markdown).ShouldBe(expected);
    }

    [Fact]
    public void A_description_of_any_length_and_a_picture_written_as_text_with_backticks_in_its_title_are_settled()
    {
        var pictures = new BookPictures(root);
        var longAlt = new string('a', 5000);

        pictures.Settle($"![{longAlt}](http://e.example/x.png)").ShouldBe(longAlt);
        var settled = pictures.Settle("![dot](data:image/gif;base64,R0lGODlhAQABAAAAACw= \"run `make`\")");

        settled.ShouldStartWith("![dot](assets/");
        settled.ShouldNotContain("base64");
    }

    [Fact]
    public void Only_a_link_this_book_was_given_counts_as_its_picture()
    {
        var file = Path.Combine(root, "fig.png");
        File.WriteAllText(file, "content");
        var pictures = new BookPictures(Path.Combine(root, "book"));
        var link = pictures.Copy(file)!;

        pictures.Settle($"![mine]({link}) ![climbs](assets/../../../outside.png) ![guessed](assets/0123abcd.png) after `code` ![last]({link})")
            .ShouldBe($"![mine]({link}) climbs guessed after `code` ![last]({link})");
    }

    [Fact]
    public void A_picture_named_many_times_is_read_once_and_one_too_large_to_be_a_picture_is_not_copied()
    {
        var file = Path.Combine(root, "fig.png");
        File.WriteAllText(file, "content");
        var pictures = new BookPictures(Path.Combine(root, "book"));
        var link = pictures.Copy(file);
        File.Delete(file);

        pictures.Copy(Path.Combine(root, ".", "fig.png")).ShouldBe(link);

        var huge = Path.Combine(root, "huge.png");
        using (var stream = File.Create(huge))
        {
            stream.SetLength(BookPictures.MaxBytes + 1);
        }

        pictures.Copy(huge).ShouldBeNull();
        Directory.GetFiles(Path.Combine(root, "book", "assets")).Length.ShouldBe(1);
    }

    [Fact]
    public void A_line_of_nothing_but_picture_openings_is_read_in_little_time()
    {
        // Code spans of every length up to a number: the line grows with the square of that number.
        static string Runs(int size)
        {
            var runs = new StringBuilder("![");
            for (var length = 1; length <= (int)(Math.Sqrt(size) * 4); length++)
            {
                runs.Append(' ').Append('`', length);
            }

            return runs.ToString();
        }

        Func<int, string>[] lines =
        [
            size => string.Concat(Enumerable.Repeat("![", size * 25)),
            Runs,
            size => string.Concat(Enumerable.Repeat("![a] ", size * 10)),
            size => "`" + string.Concat(Enumerable.Repeat("![", size * 50)) + "`",
            size => string.Concat(Enumerable.Repeat("![a](", size * 20)),
            size => string.Concat(Enumerable.Repeat("![a](x \"", size * 5)),
            size => string.Concat(Enumerable.Repeat("![a](", size * 5)) + " x)",
        ];
        foreach (var written in lines)
        {
            Growth.ShouldBeLinear(10_000, size =>
            {
                var line = written(size);
                return () => new BookPictures(root).Settle(line).ShouldBe(line);
            });
        }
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
