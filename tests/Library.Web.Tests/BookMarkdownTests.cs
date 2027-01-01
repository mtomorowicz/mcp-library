using Library.Core.Model;
using Library.Web.Reading;

namespace Library.Web.Tests;

public sealed class BookMarkdownTests
{
    private static readonly Func<string, bool> Here = _ => true;

    [Theory]
    [InlineData("<script>alert(1)</script>")]
    [InlineData("text <img src=x onerror=alert(1)> text")]
    [InlineData("<div onclick=\"alert(1)\">\n\nblock\n\n</div>")]
    [InlineData("<https://example.org/\"onmouseover=\"alert(1)>")]
    [InlineData("<!-- a comment -->")]
    public void Tags_in_the_text_are_shown_and_not_interpreted(string markdown)
    {
        var html = BookMarkdown.ToHtml("flatland", markdown, Here);

        html.ShouldNotContain("<script");
        html.ShouldNotContain("<img");
        html.ShouldNotContain("<div");
        html.ShouldNotContain("<!--");
        html.ShouldNotContain("\"onmouseover");
    }

    [Theory]
    [InlineData("[a](javascript:alert(1))")]
    [InlineData("[a](JaVaScRiPt:alert(1))")]
    [InlineData("[a](data:text/html;base64,PHNjcmlwdD4=)")]
    [InlineData("[a](chapter02.xhtml#page_9)")]
    [InlineData("[a](../Text/p3.htm)")]
    [InlineData("[a](#anchor)")]
    [InlineData("[a](/books/flatland/remove)")]
    [InlineData("[a](//example.org/x)")]
    [InlineData("[a](file:///etc/passwd)")]
    [InlineData("<javascript:alert(1)>")]
    public void Links_that_lead_nowhere_or_run_something_become_plain_text(string markdown)
    {
        var html = BookMarkdown.ToHtml("flatland", markdown, Here);

        html.ShouldNotContain("<a");
        html.ShouldNotContain("href");
    }

    [Theory]
    [InlineData("[a](https://example.org/x?a=1)", "https://example.org/x?a=1")]
    [InlineData("<http://example.org/>", "http://example.org/")]
    [InlineData("<someone@example.org>", "mailto:someone@example.org")]
    public void Web_and_mail_addresses_open_elsewhere(string markdown, string href)
    {
        var html = BookMarkdown.ToHtml("flatland", markdown, Here);

        html.ShouldContain($"href=\"{href}\"");
        html.ShouldContain("target=\"_blank\"");
        html.ShouldContain("rel=\"noopener noreferrer\"");
    }

    [Fact]
    public void Images_come_from_the_books_own_assets() =>
        BookMarkdown.ToHtml("flatland", "![A square](assets/images/fig1.png)", Here).ShouldContain("<img src=\"/books/flatland/assets/images/fig1.png\" alt=\"A square\"");

    [Theory]
    [InlineData("![A <b>square</b> & more](assets/images/fig%201.png)", "This picture is not on the server: A &lt;b&gt;square&lt;/b&gt; &amp; more")]
    [InlineData("![](assets/images/fig%201.png)", "This picture is not on the server.")]
    [InlineData("![figure](assets/images/fig%201.png)", "This picture is not on the server.")]
    public void An_image_without_its_file_leaves_its_description(string markdown, string text)
    {
        var asked = "";
        var html = BookMarkdown.ToHtml("flatland", markdown, name => { asked = name; return false; });

        html.ShouldContain($"<em class=\"missing\">{text}</em>");
        html.ShouldNotContain("<img");
        asked.ShouldBe("images/fig 1.png");
    }

    [Theory]
    [InlineData("![A square](https://example.org/track.png)")]
    [InlineData("![A square](assets/../../alice/assets/x.png)")]
    [InlineData("![A square](/etc/x.png)")]
    [InlineData("![A square](data:image/png;base64,AAAA)")]
    public void Any_other_image_leaves_its_description(string markdown)
    {
        var html = BookMarkdown.ToHtml("flatland", markdown, Here);

        html.ShouldNotContain("<img");
        html.ShouldContain("A square");
    }

    [Fact]
    public void Tables_align_without_a_style_attribute()
    {
        var html = BookMarkdown.ToHtml("flatland", "| a | b | c |\n|---|--:|:-:|\n| 1 | 2 | 3 |", Here);

        html.ShouldNotContain("style=");
        html.ShouldContain("<td>1</td>");
        html.ShouldContain("<td class=\"right\">2</td>");
        html.ShouldContain("<td class=\"center\">3</td>");
    }

    [Fact]
    public void The_chunk_of_a_hit_is_marked_and_the_first_block_has_the_anchor()
    {
        var html = BookMarkdown.ToHtml("flatland", [Chunk(0, "before"), Chunk(1, "one\n\ntwo"), Chunk(2, "after")], 1, Here);

        html.ReplaceLineEndings("\n").ShouldBe("<p>before</p>\n<p id=\"hit\" class=\"hit\">one</p>\n<p class=\"hit\">two</p>\n<p>after</p>\n");
    }

    [Fact]
    public void A_list_across_two_chunks_stays_one_list_and_only_the_items_of_the_hit_are_marked()
    {
        var html = BookMarkdown.ToHtml("flatland", [Chunk(0, "1. one\n2. two"), Chunk(1, "3. three\n4. four")], 1, Here).ReplaceLineEndings("\n");

        html.Split("<ol").Length.ShouldBe(2, html);
        html.Split("class=\"hit\"").Length.ShouldBe(3, html);
        html.IndexOf("id=\"hit\"", StringComparison.Ordinal).ShouldBeInRange(html.IndexOf("two", StringComparison.Ordinal), html.IndexOf("three", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(null)]
    [InlineData(99)]
    public void Without_a_hit_in_the_chapter_nothing_is_marked(int? hit) =>
        BookMarkdown.ToHtml("flatland", [Chunk(0, "text")], hit, Here).ShouldNotContain("hit");

    private static ChunkRecord Chunk(int ordinal, string content) => new($"id{ordinal}", "flatland", "Flatland", 2, ordinal, "Flatland", content, 10, "Section 2", null);

    [Fact]
    public void A_formula_keeps_its_underscores_braces_and_backslashes()
    {
        var html = BookMarkdown.ToHtml("specifying-systems", "The spec $\\Box[Next]_{vars} \\land \\mathrm{WF}_{vars}(Next)$ and the set $\\{a, b\\}$ cost $5 and $10.\n\n$$\nx' = x + 1 \\\\ y' = y\n$$", Here);

        html.ShouldContain("<span class=\"math\">\\(\\Box[Next]_{vars} \\land \\mathrm{WF}_{vars}(Next)\\)</span>");
        html.ShouldContain("<span class=\"math\">\\(\\{a, b\\}\\)</span>");
        html.ShouldContain("cost $5 and $10.");
        html.ShouldContain("x' = x + 1 \\\\ y' = y");
        html.ShouldNotContain("<em>");
    }
}
