using System.Text;
using Library.Infrastructure.Conversion.Epub;

namespace Library.Infrastructure.Tests.Conversion;

public sealed class HtmlDocumentTests
{
    [Fact]
    public void A_declared_single_byte_encoding_is_honoured_and_the_declaration_rewritten()
    {
        const string html = "<?xml version=\"1.0\" encoding=\"windows-1252\"?><html><body><p>caf\u00e9 \u2014 na\u00efve</p></body></html>";
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        var bytes = Encoding.GetEncoding(1252).GetBytes(html);

        var text = HtmlDocument.Decode(bytes);

        text.ShouldContain("caf\u00e9 \u2014 na\u00efve");
        text.ShouldStartWith("<?xml version=\"1.0\" encoding=\"utf-8\"?>");
    }

    [Fact]
    public void Utf8_and_utf16_documents_read_as_they_are()
    {
        const string html = "<html><head><meta charset=\"utf-8\"/></head><body><p>\u017c\u00f3\u0142w</p></body></html>";

        HtmlDocument.Decode(Encoding.UTF8.GetBytes(html)).ShouldBe(html);
        HtmlDocument.Decode([.. Encoding.Unicode.Preamble, .. Encoding.Unicode.GetBytes(html)]).ShouldBe(html);
        HtmlDocument.Decode(Encoding.UTF8.GetBytes("<?xml version=\"1.0\" encoding=\"no-such-encoding\"?><p>\u00e9</p>")).ShouldContain("\u00e9");
    }

    [Theory]
    [InlineData("<img src=\"http://tracker.example/p.png\" alt=\"x\"/>", "<img src=\"\" alt=\"x\"/>")]
    [InlineData("<img alt='x' SRC = 'HTTPS://tracker.example/p.png'>", "<img alt='x' SRC = ''>")]
    [InlineData("<img src=\"//tracker.example/p.png\"/>", "<img src=\"\"/>")]
    [InlineData("<iframe src=\"http://10.0.0.1/admin\"></iframe>", "<iframe src=\"\"></iframe>")]
    [InlineData("<img src=http://tracker.example/p.png>", "<img src=>")]
    [InlineData("<img src=\"&#104;ttp://tracker.example/p.png\"/>", "<img src=\"\"/>")]
    [InlineData("<img src=\" ftp://files.example/p.png\"/>", "<img src=\"\"/>")]
    [InlineData("<img src=\"file:///proc/self/environ\"/>", "<img src=\"\"/>")]
    [InlineData("<img src=\"/proc/self/environ\"/>", "<img src=\"\"/>")]
    [InlineData("<img src=\"C:\\Windows\\win.ini\"/>", "<img src=\"\"/>")]
    [InlineData("<img src=\"\\\\server\\share\\p.png\"/>", "<img src=\"\"/>")]
    [InlineData("<img src=\"../../outside.png\"/>", "<img src=\"\"/>")]
    [InlineData("<img src=\"%2e%2e/%2e%2e/outside.png\"/>", "<img src=\"\"/>")]
    [InlineData("<img title=\"a > b\" src=\"http://tracker.example/p.png\"/>", "<img title=\"a > b\" src=\"\"/>")]
    public void A_source_outside_the_book_is_emptied(string html, string expected)
    {
        HtmlDocument.OwnSources(html, Picture).ShouldBe(expected);
    }

    [Theory]
    [InlineData("<img src=\"images/fig-1.png\" alt=\"x\"/>", "<img src=\"assets/copy.png\" alt=\"x\"/>")]
    [InlineData("<IMG SRC='../images/fig%201.png#top'>", "<IMG SRC='assets/copy.png'>")]
    [InlineData("<img data-src=\"http://example.org/lazy.png\" src=images/fig-1.png />", "<img data-src=\"http://example.org/lazy.png\" src=assets/copy.png />")]
    public void A_picture_of_the_book_gets_the_address_of_its_copy(string html, string expected)
    {
        HtmlDocument.OwnSources(html, Picture).ShouldBe(expected);
    }

    [Theory]
    [InlineData("<img src=\"styles/book.css\"/>", "<img src=\"\"/>")]
    [InlineData("<iframe src=\"text/ch2.xhtml\"></iframe>", "<iframe src=\"\"></iframe>")]
    [InlineData("<video src=\"images/fig-1.png\"></video>", "<video src=\"\"></video>")]
    [InlineData("<image src=\"images/fig-1.png\"/>", "<image src=\"\"/>")]
    public void A_file_of_the_book_that_is_no_picture_of_an_img_is_emptied(string html, string expected)
    {
        HtmlDocument.OwnSources(html, Picture).ShouldBe(expected);
    }

    // pandoc puts the address of a base element in front of every relative link and picture.
    [Theory]
    [InlineData("<head><base href=\"http://tracker.example/\"/></head><img src=\"images/fig-1.png\"/>", "<head></head><img src=\"assets/copy.png\"/>")]
    [InlineData("<BASE HREF='file:///etc/'><img src=\"passwd?x=.png\"/>", "<img src=\"\"/>")]
    public void A_base_element_is_removed(string html, string expected)
    {
        HtmlDocument.OwnSources(html, Picture).ShouldBe(expected);
    }

    [Theory]
    [InlineData("<img src=\"data:image/png;base64,iVBORw0KGgo=\"/>")]
    [InlineData("<img src=\"\"/>")]
    [InlineData("<a href=\"http://example.org/\">a link stays a link</a>")]
    [InlineData("<p>In prose: src=\"http://example.org/x.png\" is how an image is written.</p>")]
    [InlineData("<pre>&lt;img src=\"http://example.org/x.png\"&gt;</pre>")]
    [InlineData("<p>A basement, and a &lt;base href=\"x\"&gt; in prose.</p>")]
    public void What_is_inline_or_is_no_source_stays_as_it_is(string html)
    {
        HtmlDocument.OwnSources(html, Picture).ShouldBe(html);
    }

    // The document is text/ch1.xhtml of a book: one level up is still the book.
    private static string? Picture(string source) =>
        EpubConverter.PathInside(Path.Combine(Path.GetTempPath(), "book"), Path.Combine("text", source)) is not null && source.EndsWith(".png", StringComparison.Ordinal) ? "assets/copy.png" : null;

    [Theory]
    [InlineData("<body><p>x</p><h2 class=\"t\"><a id=\"a\"></a>Chapter&nbsp;One:\n  <em>Start</em></h2></body>", "Chapter One: Start")]
    [InlineData("<body><h1> </h1><h3>Third</h3></body>", "Third")]
    [InlineData("<body><p>No heading</p><h4>Too deep</h4></body>", null)]
    public void Finds_the_first_heading_with_text(string html, string? expected)
    {
        HtmlDocument.FirstHeading(html).ShouldBe(expected);
    }

    [Theory]
    [InlineData("<img alt='src=\"data:' src=\"http://evil.example/x.png\" title='\"'>", "<img alt='src=\"data:' src=\"\" title='\"'>")]
    [InlineData("<iframe title='src=\"data:' src=\"http://evil.example/f.html\" x='\"'></iframe>", "<iframe title='src=\"data:' src=\"\" x='\"'></iframe>")]
    [InlineData("<img alt=\"src=x\" src=\"images/fig-1.png\">", "<img alt=\"src=x\" src=\"assets/fig-1.png\">")]
    [InlineData("<a href=x?src=http://evil.example/>", "<a href=x?src=http://evil.example/>")]
    [InlineData("<img SRC = 'http://evil.example/x.png' data-src=\"http://evil.example/y.png\">", "<img SRC = '' data-src=\"http://evil.example/y.png\">")]
    public void A_source_is_read_attribute_by_attribute(string html, string expected)
    {
        HtmlDocument.OwnSources(html, source => source == "images/fig-1.png" ? "assets/fig-1.png" : null).ShouldBe(expected);
    }

    [Fact]
    public void A_page_of_headings_that_are_never_closed_is_read_in_little_time()
    {
        Growth.ShouldBeLinear(400, size =>
        {
            var html = string.Concat(Enumerable.Repeat("<h1>never closed ", size));
            return () => HtmlDocument.FirstHeading(html).ShouldBeNull();
        });
    }

    [Fact]
    public void A_tag_of_long_words_without_values_is_read_in_little_time()
    {
        Growth.ShouldBeLinear(4_000, size =>
        {
            var html = "<p>x</p><a " + new string('x', size * 10) + "><a " + string.Concat(Enumerable.Repeat(new string('y', size / 4) + " ", 40)) + ">";
            return () => HtmlDocument.OwnSources(html, _ => null).ShouldBe(html);
        });

        Growth.ShouldBeLinear(250, size =>
        {
            var html = "<a " + string.Concat(Enumerable.Repeat(new string('y', 400) + " ", size)) + ">";
            return () => HtmlDocument.OwnSources(html, _ => null).ShouldBe(html);
        });
    }
}
