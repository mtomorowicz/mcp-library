using System.IO.Compression;
using Library.Infrastructure.Conversion.Epub;

namespace Library.Infrastructure.Tests.Conversion;

public sealed class EpubCoverTests : IDisposable
{
    private static readonly byte[] Png = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 1, 2, 3];
    private static readonly byte[] Jpeg = [0xFF, 0xD8, 0xFF, 0xE0, 4, 5, 6];

    private readonly string file = Path.Combine(Path.GetTempPath(), $"cover-{Guid.NewGuid():N}.epub");

    [Fact]
    public void The_marked_item_of_an_epub_3_comes_first()
    {
        Write("""<meta name="cover" content="old"/>""", """<item id="old" href="old.jpg"/><item id="new" href="images/the%20cover.png" properties="svg cover-image"/>""",
            ("OEBPS/old.jpg", Jpeg), ("OEBPS/images/the cover.png", Png));

        var cover = EpubCover.Read(file)!;
        cover.ContentType.ShouldBe("image/png");
        cover.Content.ShouldBe(Png);
    }

    [Theory]
    [InlineData("pic")]
    [InlineData("images/cover.jpg")]
    public void An_epub_2_names_the_item_or_its_address(string content)
    {
        Write($"""<meta name="cover" content="{content}"/>""", """<item id="pic" href="images/cover.jpg"/>""", ("OEBPS/images/cover.jpg", Jpeg));
        EpubCover.Read(file)!.ContentType.ShouldBe("image/jpeg");
    }

    /// <summary>A drawing can carry a script, and a page is no picture whatever the book says.</summary>
    [Theory]
    [InlineData("<svg xmlns='http://www.w3.org/2000/svg'><script>alert(1)</script></svg>")]
    [InlineData("<html><body>Cover</body></html>")]
    [InlineData("")]
    public void Only_a_picture_counts(string content)
    {
        Write("""<meta name="cover" content="pic"/>""", """<item id="pic" href="cover.jpg" media-type="image/jpeg"/>""", ("OEBPS/cover.jpg", System.Text.Encoding.UTF8.GetBytes(content)));
        EpubCover.Read(file).ShouldBeNull();
    }

    [Fact]
    public void A_book_without_a_cover_or_no_book_at_all_has_none()
    {
        Write("", """<item id="text" href="text.html"/>""");
        EpubCover.Read(file).ShouldBeNull();
        File.WriteAllText(file, "%PDF-1.7");
        EpubCover.Read(file).ShouldBeNull();
        EpubCover.Read(file + ".missing").ShouldBeNull();
    }

    public void Dispose() => File.Delete(file);

    private void Write(string meta, string items, params (string Name, byte[] Content)[] files)
    {
        using var zip = ZipFile.Open(file, ZipArchiveMode.Create);
        Add("META-INF/container.xml", """<container xmlns="urn:oasis:names:tc:opendocument:xmlns:container"><rootfiles><rootfile full-path="OEBPS/content.opf"/></rootfiles></container>"""u8);
        Add("OEBPS/content.opf", System.Text.Encoding.UTF8.GetBytes($"""<package xmlns="http://www.idpf.org/2007/opf"><metadata>{meta}</metadata><manifest>{items}</manifest></package>"""));
        foreach (var (name, content) in files)
        {
            Add(name, content);
        }

        void Add(string name, ReadOnlySpan<byte> content)
        {
            using var stream = zip.CreateEntry(name).Open();
            stream.Write(content);
        }
    }
}
