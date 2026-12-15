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

    [Fact]
    public void Text_is_unknown()
    {
        using var stream = new MemoryStream("# just markdown"u8.ToArray());

        FormatSniffer.Detect(stream).ShouldBe(BookFormat.Unknown);
    }
}
