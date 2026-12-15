using System.Xml;
using Library.Core.Abstractions;
using Library.Core.Model;
using Library.Infrastructure.Conversion;
using Microsoft.Extensions.Logging.Abstractions;

namespace Library.Infrastructure.Tests.Conversion;

public sealed class LibraryConverterTests : IDisposable
{
    private readonly string root = Directory.CreateTempSubdirectory("convert-test-").FullName;

    public void Dispose() => Directory.Delete(root, recursive: true);

    [Fact]
    public async Task A_malformed_book_is_reported_as_failed_and_the_next_file_is_still_converted()
    {
        var raw = Path.Combine(root, "raw");
        Directory.CreateDirectory(raw);
        File.Copy(Fixtures.Epub("alice-in-wonderland.epub"), Path.Combine(raw, "a-bad.epub"));
        File.Copy(Fixtures.Epub("flatland.epub"), Path.Combine(raw, "b-good.epub"));
        var converter = new LibraryConverter([new FakeEpubConverter()], NullLogger<LibraryConverter>.Instance);

        var reports = await converter.ConvertAsync(raw, Path.Combine(root, "md"), force: false, CancellationToken.None);

        reports.Select(r => r.Outcome).ShouldBe([ConversionOutcome.Failed, ConversionOutcome.Converted]);
        reports[0].Error.ShouldStartWith("XmlException");
        reports[1].Slug.ShouldBe("b-good");
    }

    [Fact]
    public async Task A_file_that_cannot_be_opened_is_a_failed_row_not_a_crash()
    {
        if (!OperatingSystem.IsWindows())
        {
            return; // Only Windows enforces the exclusive lock that makes File.OpenRead throw.
        }

        var raw = Path.Combine(root, "raw");
        Directory.CreateDirectory(raw);
        var locked = Path.Combine(raw, "a-locked.epub");
        File.Copy(Fixtures.Epub("alice-in-wonderland.epub"), locked);
        File.Copy(Fixtures.Epub("flatland.epub"), Path.Combine(raw, "b-good.epub"));
        var converter = new LibraryConverter([new FakeEpubConverter()], NullLogger<LibraryConverter>.Instance);

        using (new FileStream(locked, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            var reports = await converter.ConvertAsync(raw, Path.Combine(root, "md"), force: false, CancellationToken.None);

            reports.Select(r => r.Outcome).ShouldBe([ConversionOutcome.Failed, ConversionOutcome.Converted]);
            var error = reports[0].Error;
            error.ShouldNotBeNull();
            error.ShouldContain("IOException");
        }
    }

    [Fact]
    public async Task Two_directories_with_the_same_source_hash_do_not_crash_the_lookup()
    {
        var md = Path.Combine(root, "md");
        var source = Fixtures.Epub("flatland.epub");
        var sha = await EpubConverterHash(source);
        foreach (var slug in new[] { "flatland", "flatland-copy" })
        {
            Directory.CreateDirectory(Path.Combine(md, slug));
            BookManifestFile.Write(Path.Combine(md, slug), Manifest(slug, sha));
        }

        var converter = new LibraryConverter([new FakeEpubConverter()], NullLogger<LibraryConverter>.Instance);
        var reports = await converter.ConvertAsync(source, md, force: false, CancellationToken.None);

        reports.Single().Outcome.ShouldBe(ConversionOutcome.Unchanged);
        reports.Single().Slug.ShouldBe("flatland");
    }

    private static Task<string> EpubConverterHash(string path) => Library.Infrastructure.Conversion.Epub.EpubConverter.HashAsync(path, CancellationToken.None);

    private static BookManifest Manifest(string slug, string sha) =>
        new(new BookMetadata(slug, slug, [], null, "en", null, slug + ".epub", sha), BookFormat.Epub, "fake", DateTimeOffset.UnixEpoch, []);

    /// <summary>Throws the way a broken OPF does for files named *bad*, otherwise "converts" without touching the disk.</summary>
    private sealed class FakeEpubConverter : IConverter
    {
        public BookFormat Format => BookFormat.Epub;

        public async Task<ConversionResult> ConvertAsync(string sourcePath, string markdownRoot, CancellationToken cancellationToken)
        {
            if (Path.GetFileName(sourcePath).Contains("bad", StringComparison.Ordinal))
            {
                throw new XmlException("'&' is an unexpected token");
            }

            var slug = Path.GetFileNameWithoutExtension(sourcePath);
            var sha = await EpubConverterHash(sourcePath);
            return new ConversionResult(Manifest(slug, sha), Path.Combine(markdownRoot, slug));
        }
    }
}
