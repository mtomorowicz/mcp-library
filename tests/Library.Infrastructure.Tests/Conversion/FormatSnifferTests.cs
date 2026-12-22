using System.IO.Compression;
using Library.Core.Model;
using Library.Infrastructure.Conversion;

namespace Library.Infrastructure.Tests.Conversion;

public sealed class FormatSnifferTests
{
    [Fact]
    public void Detects_pdf_by_header_regardless_of_extension()
    {
        using var stream = new MemoryStream("%PDF-1.7\n%binary"u8.ToArray());

        FormatSniffer.Detect(stream).ShouldBe(BookFormat.Pdf);
    }

    [Fact]
    public void Detects_epub_fixture()
    {
        FormatSniffer.Detect(Fixtures.Epub("alice-in-wonderland.epub")).ShouldBe(BookFormat.Epub);
    }

    [Fact]
    public void Plain_zip_is_not_an_epub()
    {
        using var stream = new MemoryStream();
        using (var zip = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
        {
            using var writer = new StreamWriter(zip.CreateEntry("readme.txt").Open());
            writer.Write("hello");
        }

        stream.Position = 0;
        FormatSniffer.Detect(stream).ShouldBe(BookFormat.Unknown);
    }

    [Theory]
    [InlineData("application/epub+zip", true)]
    [InlineData("\uFEFFapplication/epub+zip\r\n", true)]
    [InlineData("application/zip", false)]
    [InlineData("application/epub+zip and then some", false)]
    public void A_zip_is_an_epub_by_its_mimetype_entry(string mimetype, bool epub)
    {
        using var stream = Zip(("mimetype", mimetype), ("META-INF/container.xml", "<container/>"));

        FormatSniffer.Detect(stream).ShouldBe(epub ? BookFormat.Epub : BookFormat.Unknown);
    }

    [Fact]
    public void A_mimetype_entry_of_any_size_is_judged_by_its_first_bytes()
    {
        using var bomb = Zip(("mimetype", new string(' ', 64) + new string('a', 32 * 1024 * 1024)));
        using var padded = Zip(("mimetype", "application/epub+zip" + new string('\n', 4 * 1024 * 1024)));

        FormatSniffer.Detect(bomb).ShouldBe(BookFormat.Unknown);
        FormatSniffer.Detect(padded).ShouldBe(BookFormat.Epub);
    }

    private static MemoryStream Zip(params (string Name, string Content)[] entries)
    {
        var stream = new MemoryStream();
        using (var zip = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var (name, content) in entries)
            {
                using var writer = new StreamWriter(zip.CreateEntry(name).Open(), new System.Text.UTF8Encoding(false));
                writer.Write(content);
            }
        }

        stream.Position = 0;
        return stream;
    }

    [Fact]
    public void Text_is_unknown()
    {
        using var stream = new MemoryStream("# just markdown"u8.ToArray());

        FormatSniffer.Detect(stream).ShouldBe(BookFormat.Unknown);
    }
}
