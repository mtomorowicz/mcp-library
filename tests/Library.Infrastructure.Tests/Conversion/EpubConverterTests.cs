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
    public async Task Converts_alice_into_front_matter_and_twelve_chapters()
    {
        var result = await Converter.ConvertAsync(Fixtures.Epub("alice-in-wonderland.epub"), root, null, CancellationToken.None);

        result.Manifest.Book.Slug.ShouldBe("alice-s-adventures-in-wonderland");
        result.Manifest.Format.ShouldBe(BookFormat.Epub);
        result.Manifest.Converter.ShouldStartWith("pandoc ");
        result.Manifest.Chapters.Count.ShouldBe(13);
        result.Manifest.Chapters[0].ShouldSatisfyAllConditions(
            c => c.Ordinal.ShouldBe(0),
            c => c.SkipIndex.ShouldBeTrue(),
            c => c.RelativePath.ShouldBe("00-front-matter.md"));
        result.Manifest.Chapters.Skip(1).Select(c => c.Ordinal).ShouldBe(Enumerable.Range(1, 12));
        result.Manifest.Chapters.Skip(1).ShouldAllBe(c => c.Tokens > 1000);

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
