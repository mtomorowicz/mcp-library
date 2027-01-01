using System.IO.Compression;
using Library.Core.Model;
using Library.Core.Tokenization;
using Library.Infrastructure.Conversion;
using Library.Infrastructure.Conversion.Epub;
using Library.Infrastructure.Markdown;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace Library.Infrastructure.Tests.Conversion;

[Trait("Category", "Converter")]
public sealed class EpubConverterTests : IDisposable
{
    private readonly string root = Directory.CreateTempSubdirectory("epub-convert-").FullName;

    private static EpubConverter Converter => new(
        new ProcessRunner(NullLogger<ProcessRunner>.Instance),
        new BgeM3TokenCounter(),
        Options.Create(new ConversionOptions()),
        NullLogger<EpubConverter>.Instance);

    [ConverterFact("pandoc")]
    public async Task Converts_alice_into_front_matter_twelve_chapters_and_the_licence()
    {
        var result = await Converter.ConvertAsync(Fixtures.Epub("alice-in-wonderland.epub"), root, null, CancellationToken.None);

        result.Manifest.Book.Slug.ShouldBe("alice-s-adventures-in-wonderland");
        result.Manifest.Format.ShouldBe(BookFormat.Epub);
        result.Manifest.Converter.ShouldStartWith("pandoc ");
        result.Manifest.Chapters.Count.ShouldBe(14);
        result.Manifest.Chapters[0].ShouldSatisfyAllConditions(
            c => c.Ordinal.ShouldBe(0),
            c => c.SkipIndex.ShouldBeTrue(),
            c => c.RelativePath.ShouldBe("00-front-matter.md"));
        result.Manifest.Chapters.Skip(1).Select(c => c.Ordinal).ShouldBe(Enumerable.Range(1, 13));
        result.Manifest.Chapters.Skip(1).ShouldAllBe(c => c.Tokens > 1000);

        // The licence shares a file with the last chapter; it is cut off at its anchor and left out of the index.
        result.Manifest.Chapters[13].ShouldSatisfyAllConditions(
            c => c.Title.ShouldBe("THE FULL PROJECT GUTENBERG™ LICENSE"),
            c => c.SkipIndex.ShouldBeTrue());
        var last = await File.ReadAllTextAsync(Path.Combine(result.Directory, result.Manifest.Chapters[12].RelativePath));
        last.ShouldContain("Wonderland of long ago");
        last.ShouldNotContain("Section 1. General Terms of Use");

        var chapterOne = Path.Combine(result.Directory, result.Manifest.Chapters[1].RelativePath);
        File.Exists(chapterOne).ShouldBeTrue();
        var (front, body) = ChapterFrontMatter.Parse(await File.ReadAllTextAsync(chapterOne));
        front.ShouldNotBeNull();
        front.Book.ShouldBe("alice-s-adventures-in-wonderland");
        front.Chapter.ShouldBe(1);
        body.ShouldStartWith("# ");
        body.ShouldContain("Rabbit");

        // Records with collection members compare by reference, so the round trip is checked field by field.
        var reread = BookManifestFile.Read(Path.Combine(result.Directory, "book.json"));
        reread.Book.ShouldSatisfyAllConditions(
            b => b.Slug.ShouldBe(result.Manifest.Book.Slug),
            b => b.Title.ShouldBe(result.Manifest.Book.Title),
            b => b.Authors.ShouldBe(result.Manifest.Book.Authors),
            b => b.SourceSha256.ShouldBe(result.Manifest.Book.SourceSha256));
        reread.Chapters.ShouldBe(result.Manifest.Chapters);
        reread.ConvertedAt.ShouldBe(result.Manifest.ConvertedAt);
    }

    [ConverterFact("pandoc")]
    public async Task Library_converter_skips_unchanged_sources_and_reports_unsupported_files()
    {
        var raw = Path.Combine(root, "raw");
        Directory.CreateDirectory(raw);
        File.Copy(Fixtures.Epub("flatland.epub"), Path.Combine(raw, "renamed-book.bin"));
        await File.WriteAllTextAsync(Path.Combine(raw, "notes.txt"), "not a book");
        var markdown = Path.Combine(root, "md");
        var library = new LibraryConverter([Converter], Options.Create(new ConversionOptions()), NullLogger<LibraryConverter>.Instance);

        var first = await library.ConvertAsync(raw, markdown, force: false, CancellationToken.None);
        first.Select(r => r.Outcome).ShouldBe([ConversionOutcome.Unsupported, ConversionOutcome.Converted]);
        first[1].Slug.ShouldBe("flatland");

        var written = Directory.GetFiles(Path.Combine(markdown, "flatland"), "*.md").Select(File.GetLastWriteTimeUtc).Max();
        var second = await library.ConvertAsync(raw, markdown, force: false, CancellationToken.None);
        second[1].Outcome.ShouldBe(ConversionOutcome.Unchanged);
        Directory.GetFiles(Path.Combine(markdown, "flatland"), "*.md").Select(File.GetLastWriteTimeUtc).Max().ShouldBe(written);
    }

    [ConverterFact("pandoc")]
    public async Task Converts_flatland_into_its_twenty_two_sections()
    {
        var result = await Converter.ConvertAsync(Fixtures.Epub("flatland.epub"), root, null, CancellationToken.None);

        var chapters = result.Manifest.Chapters;
        chapters.Select(c => c.Ordinal).ShouldBe(Enumerable.Range(0, 24));
        chapters[0].ShouldSatisfyAllConditions(c => c.Title.ShouldBe("Front matter"), c => c.SkipIndex.ShouldBeTrue());
        chapters[23].ShouldSatisfyAllConditions(c => c.Title.ShouldBe("THE FULL PROJECT GUTENBERG™ LICENSE"), c => c.SkipIndex.ShouldBeTrue());
        chapters.Skip(1).Take(22).ShouldAllBe(c => !c.SkipIndex && c.Tokens > 500 && c.Title.StartsWith($"Section {c.Ordinal}. "));

        var eighteen = await File.ReadAllTextAsync(Path.Combine(result.Directory, chapters[18].RelativePath));
        eighteen.ShouldContain("An unspeakable horror seized me.");
        eighteen.ShouldNotContain("Section 19.");
        var thirteen = await File.ReadAllTextAsync(Path.Combine(result.Directory, chapters[13].RelativePath));
        thirteen.ShouldContain("PART II: OTHER WORLDS");
        thirteen.ShouldContain("O brave new worlds");
    }

    [ConverterFact("pandoc")]
    public async Task A_book_without_a_table_of_contents_takes_its_chapters_from_the_headings()
    {
        var source = Path.Combine(root, "no-toc.epub");
        using (var zip = ZipFile.Open(source, ZipArchiveMode.Create))
        {
            Write(zip, "mimetype", "application/epub+zip");
            Write(zip, "META-INF/container.xml", """<?xml version="1.0"?><container version="1.0" xmlns="urn:oasis:names:tc:opendocument:xmlns:container"><rootfiles><rootfile full-path="content.opf" media-type="application/oebps-package+xml"/></rootfiles></container>""");
            Write(zip, "content.opf", """
                <?xml version="1.0"?>
                <package xmlns="http://www.idpf.org/2007/opf" version="3.0" unique-identifier="id">
                  <metadata xmlns:dc="http://purl.org/dc/elements/1.1/"><dc:identifier id="id">x</dc:identifier><dc:title>Three Fables</dc:title><dc:language>en</dc:language></metadata>
                  <manifest>
                    <item id="a" href="a.xhtml" media-type="application/xhtml+xml"/>
                    <item id="b" href="b.xhtml" media-type="application/xhtml+xml"/>
                    <item id="c" href="c.xhtml" media-type="application/xhtml+xml"/>
                  </manifest>
                  <spine><itemref idref="a"/><itemref idref="b"/><itemref idref="c"/></spine>
                </package>
                """.TrimStart());
            Write(zip, "a.xhtml", "<html xmlns=\"http://www.w3.org/1999/xhtml\"><body><h1>The Fox</h1><p>A fox story about sour grapes.</p></body></html>");
            Write(zip, "b.xhtml", "<html xmlns=\"http://www.w3.org/1999/xhtml\"><body><p>The story of the fox goes on.</p></body></html>");
            Write(zip, "c.xhtml", "<html xmlns=\"http://www.w3.org/1999/xhtml\"><body><h1>The Crow</h1><p>A crow story about cheese.</p></body></html>");
        }

        var result = await Converter.ConvertAsync(source, root, null, CancellationToken.None);

        result.Manifest.Chapters.Select(c => (c.Ordinal, c.Title, c.SkipIndex)).ShouldBe([(1, "The Fox", false), (2, "The Crow", false)]);
        (await File.ReadAllTextAsync(Path.Combine(result.Directory, result.Manifest.Chapters[0].RelativePath))).ShouldContain("goes on");

        static void Write(ZipArchive zip, string name, string content)
        {
            using var writer = new StreamWriter(zip.CreateEntry(name).Open());
            writer.Write(content);
        }
    }

    [ConverterFact("pandoc")]
    public async Task A_book_cannot_make_the_converter_call_an_address_and_keeps_its_own_pictures()
    {
        using var listener = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
        listener.Start();
        using var done = new CancellationTokenSource();
        var calls = 0;

        // Every call is hung up on at once, so a converter that does call fails this test instead of waiting for an answer.
        var hangingUp = Task.Run(async () =>
        {
            try
            {
                while (true)
                {
                    using var caller = await listener.AcceptTcpClientAsync(done.Token);
                    Interlocked.Increment(ref calls);
                }
            }
            catch (OperationCanceledException)
            {
            }
        });
        var remote = $"http://127.0.0.1:{((System.Net.IPEndPoint)listener.LocalEndpoint).Port}";
        var source = Path.Combine(root, "calls-home.epub");
        using (var zip = ZipFile.Open(source, ZipArchiveMode.Create))
        {
            Write(zip, "mimetype", "application/epub+zip"u8.ToArray());
            Write(zip, "META-INF/container.xml", """<?xml version="1.0"?><container version="1.0" xmlns="urn:oasis:names:tc:opendocument:xmlns:container"><rootfiles><rootfile full-path="content.opf" media-type="application/oebps-package+xml"/></rootfiles></container>"""u8.ToArray());
            Write(zip, "content.opf", """
                <?xml version="1.0"?>
                <package xmlns="http://www.idpf.org/2007/opf" version="3.0" unique-identifier="id">
                  <metadata xmlns:dc="http://purl.org/dc/elements/1.1/"><dc:identifier id="id">x</dc:identifier><dc:title>Calls Home</dc:title><dc:language>en</dc:language></metadata>
                  <manifest>
                    <item id="a" href="text/a.xhtml" media-type="application/xhtml+xml"/>
                    <item id="p" href="images/dot.png" media-type="image/png"/>
                  </manifest>
                  <spine><itemref idref="a"/></spine>
                </package>
                """u8.ToArray());
            Write(zip, "text/a.xhtml", System.Text.Encoding.UTF8.GetBytes(
                $"<html xmlns=\"http://www.w3.org/1999/xhtml\"><head><base href=\"{remote}/\"/></head><body><h1>The Chapter</h1><p>Before. <img src=\"{remote}/pixel.png\" alt=\"a tracking pixel\"/> " +
                $"<img src=\"../images/dot.png\" alt=\"a dot\"/> After.</p><iframe src=\"{remote}/frame.html\"></iframe>" +
                // Forms the page rewriting does not recognise as a tag; pandoc does, and must still not follow them.
                $"<p><img title=a\"b src={remote}/quote.png> <img alt=\"drawn\" src=\"data:image/svg+xml;base64,{Convert.ToBase64String("<svg xmlns='http://www.w3.org/2000/svg'/>"u8)}\"/></p>" +
                $"<svg xmlns=\"http://www.w3.org/2000/svg\" width=\"4\" height=\"4\"><rect width=\"4\" height=\"4\"/></svg><IMG SRC=\"{remote}/unclosed.png\"</body></html>"));
            // The smallest PNG there is: one transparent pixel.
            Write(zip, "images/dot.png", Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mNkYPhfDwAChwGA60e6kgAAAABJRU5ErkJggg=="));
        }

        var result = await Converter.ConvertAsync(source, root, null, CancellationToken.None);

        await done.CancelAsync();
        await hangingUp;
        calls.ShouldBe(0);
        var chapter = await File.ReadAllTextAsync(Path.Combine(result.Directory, result.Manifest.Chapters.Single().RelativePath));
        chapter.ShouldContain("Before. a tracking pixel ![a dot](assets/");
        chapter.ShouldNotContain("127.0.0.1");
        Directory.GetFiles(Path.Combine(result.Directory, "assets"), "*.png", SearchOption.AllDirectories).ShouldHaveSingleItem();
        chapter.ShouldNotContain("data:");
        chapter.ShouldContain("![drawn](assets/");
        Directory.GetFiles(Path.Combine(result.Directory, "assets"), "*.svg").Length.ShouldBe(2);

        static void Write(ZipArchive zip, string name, byte[] content)
        {
            using var entry = zip.CreateEntry(name).Open();
            entry.Write(content);
        }
    }

    [ConverterFact("pandoc")]
    public async Task A_book_cannot_make_the_converter_copy_a_file_from_outside_it()
    {
        var outside = Directory.CreateDirectory(Path.Combine(root, "outside")).FullName;
        await File.WriteAllTextAsync(Path.Combine(outside, "secret.txt"), "the-secret");
        var address = new Uri(outside + Path.DirectorySeparatorChar).AbsoluteUri;
        var source = OnePageEpub("reads-files.epub", "Reads Files",
            $"<html xmlns=\"http://www.w3.org/1999/xhtml\"><head><base href=\"{address}\"/></head><body><h1>The Chapter</h1>" +
            $"<p>One <img src=\"secret.txt?a=.png\" alt=\"first\"/> two <img title=a\"b src={address}secret.txt> three <img src=\"../../outside/secret.txt\" alt=\"third\"/>.</p></body></html>");

        var result = await Converter.ConvertAsync(source, Path.Combine(root, "md"), null, CancellationToken.None);

        Directory.GetFiles(result.Directory, "*", SearchOption.AllDirectories)
            .ShouldAllBe(file => !File.ReadAllText(file).Contains("the-secret", StringComparison.Ordinal));
        Directory.Exists(Path.Combine(result.Directory, "assets")).ShouldBeFalse();
        (await File.ReadAllTextAsync(Path.Combine(result.Directory, result.Manifest.Chapters.Single().RelativePath))).ShouldContain("One first two");
    }

    [ConverterFact("pandoc")]
    public async Task A_book_with_nothing_to_read_fails_instead_of_becoming_an_empty_book()
    {
        var source = OnePageEpub("empty.epub", "Empty", "<html xmlns=\"http://www.w3.org/1999/xhtml\"><body><p>x</p></body></html>", spine: "no-such-item");

        (await Should.ThrowAsync<InvalidDataException>(() => Converter.ConvertAsync(source, Path.Combine(root, "md"), null, CancellationToken.None))).Message.ShouldContain("nothing to read");

        Directory.Exists(Path.Combine(root, "md", "empty")).ShouldBeFalse();
    }

    private string OnePageEpub(string name, string title, string page, string spine = "a", params (string Name, byte[] Content)[] files)
    {
        var source = Path.Combine(root, name);
        using var zip = ZipFile.Open(source, ZipArchiveMode.Create);
        Write("mimetype", "application/epub+zip"u8.ToArray());
        Write("META-INF/container.xml", """<?xml version="1.0"?><container version="1.0" xmlns="urn:oasis:names:tc:opendocument:xmlns:container"><rootfiles><rootfile full-path="content.opf" media-type="application/oebps-package+xml"/></rootfiles></container>"""u8.ToArray());
        Write("content.opf", System.Text.Encoding.UTF8.GetBytes($"""
            <?xml version="1.0"?>
            <package xmlns="http://www.idpf.org/2007/opf" version="3.0" unique-identifier="id">
              <metadata xmlns:dc="http://purl.org/dc/elements/1.1/"><dc:identifier id="id">x</dc:identifier><dc:title>{title}</dc:title><dc:language>en</dc:language></metadata>
              <manifest><item id="a" href="text/a.xhtml" media-type="application/xhtml+xml"/></manifest>
              <spine><itemref idref="{spine}"/></spine>
            </package>
            """));
        Write("text/a.xhtml", System.Text.Encoding.UTF8.GetBytes(page));
        foreach (var file in files)
        {
            Write(file.Name, file.Content);
        }

        return source;

        void Write(string entry, byte[] content)
        {
            using var stream = zip.CreateEntry(entry).Open();
            stream.Write(content);
        }
    }

    [Theory]
    [InlineData("OEBPS/ch1.xhtml", true)]
    [InlineData("ch1.xhtml", true)]
    [InlineData("../outside.xhtml", false)]
    [InlineData("a/../../outside.xhtml", false)]
    public void A_spine_entry_must_stay_inside_the_extracted_book(string document, bool inside)
    {
        (EpubConverter.PathInside(root, document) is not null).ShouldBe(inside);
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(root, recursive: true);
        }
        catch (IOException)
        {
        }
    }
}
