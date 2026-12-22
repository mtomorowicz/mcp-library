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
    [InlineData("<body><p>x</p><h2 class=\"t\"><a id=\"a\"></a>Chapter&nbsp;One:\n  <em>Start</em></h2></body>", "Chapter One: Start")]
    [InlineData("<body><h1> </h1><h3>Third</h3></body>", "Third")]
    [InlineData("<body><p>No heading</p><h4>Too deep</h4></body>", null)]
    public void Finds_the_first_heading_with_text(string html, string? expected)
    {
        HtmlDocument.FirstHeading(html).ShouldBe(expected);
    }
}
