using System.Xml;
using Library.Core.Abstractions;
using Library.Core.Model;
using Library.Infrastructure.Conversion;
using Library.Infrastructure.Conversion.Epub;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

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
        var converter = Converter();

        var reports = await converter.ConvertAsync(raw, Path.Combine(root, "md"), force: false, CancellationToken.None);

        reports.Select(r => r.Outcome).ShouldBe([ConversionOutcome.Failed, ConversionOutcome.Converted]);
        reports[0].Error.ShouldStartWith("XmlException");
        reports[1].Slug.ShouldBe("flatland");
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
        var converter = Converter();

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

        var converter = Converter();
        var reports = await converter.ConvertAsync(source, md, force: false, CancellationToken.None);

        reports.Single().Outcome.ShouldBe(ConversionOutcome.Unchanged);
        reports.Single().Slug.ShouldBe("flatland");
    }

    [Fact]
    public async Task Another_copy_of_a_book_on_the_shelf_is_a_duplicate_unless_it_is_an_epub_replacing_a_pdf_or_force_is_given()
    {
        var md = Path.Combine(root, "md");
        Directory.CreateDirectory(Path.Combine(md, "alice-from-pdf"));
        BookManifestFile.Write(Path.Combine(md, "alice-from-pdf"), Manifest("alice-from-pdf", "sha-of-the-pdf", "Alice's Adventures In Wonderland", ["Carroll, Lewis"], BookFormat.Pdf));
        Directory.CreateDirectory(Path.Combine(md, "flatland"));
        BookManifestFile.Write(Path.Combine(md, "flatland"), Manifest("flatland", "sha-of-another-epub", "Flatland: A Romance of Many Dimensions", ["Edwin Abbott Abbott"], BookFormat.Epub));
        var raw = Path.Combine(root, "raw");
        Directory.CreateDirectory(raw);
        File.Copy(Fixtures.Epub("alice-in-wonderland.epub"), Path.Combine(raw, "alice.epub"));
        File.Copy(Fixtures.Epub("flatland.epub"), Path.Combine(raw, "flatland.epub"));
        File.Copy(Fixtures.Epub("flatland.epub"), Path.Combine(raw, "flatland-copy.epub"));
        var converter = Converter();

        var reports = await converter.ConvertAsync(raw, md, force: false, CancellationToken.None);

        // The EPUB of the book held as a PDF takes the PDF's slug; the EPUB already on the shelf (other hash, same title and author) is a duplicate;
        // the second copy in the same batch repeats the first and is reported against its file name.
        reports.Select(r => (Path.GetFileName(r.Source), r.Outcome)).ShouldBe(
        [
            ("alice.epub", ConversionOutcome.Converted),
            ("flatland-copy.epub", ConversionOutcome.Duplicate),
            ("flatland.epub", ConversionOutcome.Duplicate),
        ]);
        reports[0].Slug.ShouldBe("alice-from-pdf");
        reports[0].Note.ShouldBe("replaces the PDF alice-from-pdf");
        reports[1].Note.ShouldBe("duplicate of flatland");
        reports[2].Note.ShouldBe("duplicate of flatland");

        var forced = await converter.ConvertAsync(Path.Combine(raw, "flatland.epub"), md, force: true, CancellationToken.None);
        forced.Single().Outcome.ShouldBe(ConversionOutcome.Converted);
        forced.Single().Slug.ShouldBe("flatland-2");
    }

    [Fact]
    public async Task A_dry_run_plans_every_file_and_writes_nothing()
    {
        var md = Path.Combine(root, "md");
        Directory.CreateDirectory(Path.Combine(md, "flatland"));
        BookManifestFile.Write(Path.Combine(md, "flatland"), Manifest("flatland", "sha-of-another-epub", "Flatland: A Romance of Many Dimensions", ["Edwin Abbott Abbott"], BookFormat.Epub));
        var raw = Path.Combine(root, "raw");
        Directory.CreateDirectory(raw);
        File.Copy(Fixtures.Epub("alice-in-wonderland.epub"), Path.Combine(raw, "alice.epub"));
        File.Copy(Fixtures.Epub("flatland.epub"), Path.Combine(raw, "flatland.epub"));

        var reports = await Converter().ConvertAsync(raw, md, force: false, dryRun: true, CancellationToken.None);

        reports.Select(r => (Path.GetFileName(r.Source), r.Outcome)).ShouldBe([("alice.epub", ConversionOutcome.Planned), ("flatland.epub", ConversionOutcome.Duplicate)]);
        reports[0].Slug.ShouldBe("alice-s-adventures-in-wonderland");
        reports[0].Note.ShouldBe("would convert as alice-s-adventures-in-wonderland");
        Directory.Exists(Path.Combine(md, "alice-s-adventures-in-wonderland")).ShouldBeFalse();
    }

    [Fact]
    public async Task A_file_with_no_title_and_no_isbn_needs_metadata_and_overrides_push_it_through_alone()
    {
        var md = Path.Combine(root, "md");
        var raw = Path.Combine(root, "raw");
        Directory.CreateDirectory(raw);
        var untitled = Path.Combine(raw, "untitled-scan.epub");
        File.Copy(Fixtures.Epub("alice-in-wonderland.epub"), untitled);
        File.Copy(Fixtures.Epub("flatland.epub"), Path.Combine(raw, "flatland.epub"));
        var converter = Converter();

        var reports = await converter.ConvertAsync(raw, md, force: false, CancellationToken.None);

        reports.Select(r => (Path.GetFileName(r.Source), r.Outcome)).ShouldBe([("flatland.epub", ConversionOutcome.Converted), ("untitled-scan.epub", ConversionOutcome.NeedsMetadata)]);
        reports[1].Note!.ShouldContain("--title, --author and --slug");
        Directory.Exists(Path.Combine(md, "untitled-scan")).ShouldBeFalse();

        var overrides = new BookOverrides("alice-by-hand", "Alice, Named by Hand", ["Lewis Carroll"]);
        var planned = await converter.ConvertAsync(untitled, md, force: false, dryRun: true, overrides, CancellationToken.None);
        planned.Single().Outcome.ShouldBe(ConversionOutcome.Planned);
        planned.Single().Note.ShouldBe("would convert as alice-by-hand");

        var converted = await converter.ConvertAsync(untitled, md, force: false, dryRun: false, overrides, CancellationToken.None);
        converted.Single().Outcome.ShouldBe(ConversionOutcome.Converted);
        converted.Single().Slug.ShouldBe("alice-by-hand");
        converter.LastOverrides.ShouldBe(overrides);

        await Should.ThrowAsync<ArgumentException>(() => converter.ConvertAsync(raw, md, force: false, dryRun: false, overrides, CancellationToken.None));
    }

    [Theory]
    [InlineData("../raw", "is not a slug")]
    [InlineData("Alice", "is not a slug")]
    [InlineData("a/b", "is not a slug")]
    [InlineData("flatland", "belongs to 'Flatland")]
    public async Task A_slug_given_by_hand_must_be_a_slug_and_must_not_be_another_book(string slug, string problem)
    {
        var md = Path.Combine(root, "md");
        var raw = Path.Combine(root, "raw");
        Directory.CreateDirectory(raw);
        File.Copy(Fixtures.Epub("alice-in-wonderland.epub"), Path.Combine(raw, "alice.epub"));
        Directory.CreateDirectory(Path.Combine(md, "flatland"));
        BookManifestFile.Write(Path.Combine(md, "flatland"), Manifest("flatland", "sha-of-flatland", "Flatland: A Romance of Many Dimensions"));
        var converter = Converter();

        foreach (var force in new[] { false, true })
        {
            var report = (await converter.ConvertAsync(Path.Combine(raw, "alice.epub"), md, force, dryRun: false, new BookOverrides(slug, null, null), CancellationToken.None)).Single();

            report.Outcome.ShouldBe(ConversionOutcome.Failed);
            report.Error!.ShouldContain(problem);
        }

        Directory.GetFiles(raw).ShouldHaveSingleItem();
        BookManifestFile.Read(Path.Combine(md, "flatland", BookManifestFile.FileName)).Book.Title.ShouldStartWith("Flatland");
    }

    [Fact]
    public async Task A_folder_whose_manifest_cannot_be_read_is_still_a_book_and_is_not_replaced()
    {
        var md = Path.Combine(root, "md");
        var raw = Path.Combine(root, "raw");
        Directory.CreateDirectory(raw);
        File.Copy(Fixtures.Epub("flatland.epub"), Path.Combine(raw, "flatland.epub"));
        Directory.CreateDirectory(Path.Combine(md, "flatland"));
        const string edited = "{ \"book\": { \"title\": \"Flatland\", }";
        File.WriteAllText(Path.Combine(md, "flatland", BookManifestFile.FileName), edited);
        Directory.CreateDirectory(Path.Combine(md, "emptied"));
        File.WriteAllText(Path.Combine(md, "emptied", BookManifestFile.FileName), "{}");
        var converter = Converter();

        var named = (await converter.ConvertAsync(Path.Combine(raw, "flatland.epub"), md, force: true, dryRun: false, new BookOverrides("flatland", null, null), CancellationToken.None)).Single();
        var unnamed = (await converter.ConvertAsync(Path.Combine(raw, "flatland.epub"), md, force: false, CancellationToken.None)).Single();

        named.Outcome.ShouldBe(ConversionOutcome.Failed);
        named.Error!.ShouldContain("cannot be read");
        unnamed.Outcome.ShouldBe(ConversionOutcome.Converted);
        unnamed.Slug.ShouldBe("flatland-2");
        File.ReadAllText(Path.Combine(md, "flatland", BookManifestFile.FileName)).ShouldBe(edited);
    }

    [Fact]
    public async Task A_forced_conversion_goes_back_to_the_folder_the_book_is_in()
    {
        var md = Path.Combine(root, "md");
        var raw = Path.Combine(root, "raw");
        Directory.CreateDirectory(raw);
        var source = Path.Combine(raw, "flatland.epub");
        File.Copy(Fixtures.Epub("flatland.epub"), source);
        Directory.CreateDirectory(Path.Combine(md, "the-square-book"));
        BookManifestFile.Write(Path.Combine(md, "the-square-book"), Manifest("the-square-book", await EpubConverterHash(source), "Flatland: A Romance of Many Dimensions"));
        var converter = Converter();

        var forced = (await converter.ConvertAsync(source, md, force: true, CancellationToken.None)).Single();

        forced.Outcome.ShouldBe(ConversionOutcome.Converted);
        forced.Slug.ShouldBe("the-square-book");
        Directory.GetDirectories(md).Select(Path.GetFileName).ShouldBe(["the-square-book"]);
    }

    [Fact]
    public async Task Epubs_convert_in_parallel_and_reports_keep_the_source_order()
    {
        var raw = Path.Combine(root, "raw");
        Directory.CreateDirectory(raw);
        File.Copy(Fixtures.Epub("alice-in-wonderland.epub"), Path.Combine(raw, "a.epub"));
        File.Copy(Fixtures.Epub("flatland.epub"), Path.Combine(raw, "b.epub"));
        var fake = new FakeEpubConverter { MeetingSize = 2 };
        var converter = new LibraryConverter([fake], Options.Create(new ConversionOptions { Parallelism = 2 }), NullLogger<LibraryConverter>.Instance);

        var reports = await converter.ConvertAsync(raw, Path.Combine(root, "md"), force: false, CancellationToken.None);

        reports.Select(r => r.Outcome).ShouldBe([ConversionOutcome.Converted, ConversionOutcome.Converted]);
        reports.Select(r => r.Slug).ShouldBe(["alice-s-adventures-in-wonderland", "flatland"]);
    }

    [Fact]
    public async Task Two_books_with_one_title_never_take_the_folder_of_a_third_on_the_shelf()
    {
        var md = Path.Combine(root, "md");
        Directory.CreateDirectory(Path.Combine(md, "shared-title-2"));
        BookManifestFile.Write(Path.Combine(md, "shared-title-2"), Manifest("shared-title-2", "sha-of-a-third-book", "Shared Title", ["Third Author"]));
        var raw = Path.Combine(root, "raw");
        Directory.CreateDirectory(raw);
        File.Copy(Fixtures.Epub("alice-in-wonderland.epub"), Path.Combine(raw, "a.epub"));
        File.Copy(Fixtures.Epub("flatland.epub"), Path.Combine(raw, "b.epub"));
        var fake = new FakeEpubConverter
        {
            Probes =
            {
                ["a.epub"] = new BookProbe("Shared Title", ["First Author"], []),
                ["b.epub"] = new BookProbe("Shared Title", ["Second Author"], []),
            },
        };

        var reports = await new TestConverter(fake).ConvertAsync(raw, md, force: true, CancellationToken.None);

        reports.Select(r => (r.Outcome, r.Slug)).ShouldBe([(ConversionOutcome.Converted, "shared-title"), (ConversionOutcome.Converted, "shared-title-3")]);
    }

    private static TestConverter Converter() => new(new FakeEpubConverter());

    /// <summary>The library converter over one fake, with the overrides the fake last received.</summary>
    private sealed class TestConverter(FakeEpubConverter fake)
    {
        private readonly LibraryConverter inner = new([fake], Options.Create(new ConversionOptions()), NullLogger<LibraryConverter>.Instance);

        public BookOverrides? LastOverrides => fake.LastOverrides;

        public Task<IReadOnlyList<ConversionReport>> ConvertAsync(string path, string markdownRoot, bool force, CancellationToken cancellationToken) =>
            inner.ConvertAsync(path, markdownRoot, force, cancellationToken);

        public Task<IReadOnlyList<ConversionReport>> ConvertAsync(string path, string markdownRoot, bool force, bool dryRun, CancellationToken cancellationToken) =>
            inner.ConvertAsync(path, markdownRoot, force, dryRun, cancellationToken);

        public Task<IReadOnlyList<ConversionReport>> ConvertAsync(string path, string markdownRoot, bool force, bool dryRun, BookOverrides? overrides, CancellationToken cancellationToken) =>
            inner.ConvertAsync(path, markdownRoot, force, dryRun, overrides, cancellationToken);
    }

    private static Task<string> EpubConverterHash(string path) => Library.Infrastructure.Conversion.Epub.EpubConverter.HashAsync(path, CancellationToken.None);

    private static BookManifest Manifest(string slug, string sha, string? title = null, string[]? authors = null, BookFormat format = BookFormat.Epub) =>
        new(new BookMetadata(slug, title ?? slug, authors ?? [], null, "en", null, slug + ".epub", sha), format, "fake", DateTimeOffset.UnixEpoch, []);

    /// <summary>
    /// Probes the real EPUB metadata (a file named *untitled* probes as having none, like a scanned PDF), throws the way a
    /// broken OPF does for files named *bad*, otherwise "converts" without touching the disk.
    /// </summary>
    private sealed class FakeEpubConverter : IConverter
    {
        private readonly TaskCompletionSource everyoneArrived = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int arrived;

        public BookFormat Format => BookFormat.Epub;

        /// <summary>No conversion finishes before this many have started, so a sequential run times out whatever the machine's speed.</summary>
        public int MeetingSize { get; init; } = 1;

        public BookOverrides? LastOverrides { get; private set; }

        /// <summary>What a file probes as, by file name, in place of its own metadata.</summary>
        public Dictionary<string, BookProbe> Probes { get; } = [];

        public ValueTask<BookProbe> ProbeAsync(string sourcePath, CancellationToken cancellationToken)
        {
            if (Probes.TryGetValue(Path.GetFileName(sourcePath), out var probe))
            {
                return ValueTask.FromResult(probe);
            }

            if (Path.GetFileName(sourcePath).Contains("untitled", StringComparison.Ordinal))
            {
                return ValueTask.FromResult(new BookProbe(null, [], []));
            }

            var metadata = EpubPackage.Open(sourcePath).Metadata;
            return ValueTask.FromResult(new BookProbe(metadata.Title, metadata.Creators, metadata.Isbn is null ? [] : [metadata.Isbn], metadata.Year));
        }

        public async Task<ConversionResult> ConvertAsync(string sourcePath, string markdownRoot, BookOverrides? manual, CancellationToken cancellationToken)
        {
            LastOverrides = manual;
            var slug = manual?.Slug;
            if (Path.GetFileName(sourcePath).Contains("bad", StringComparison.Ordinal))
            {
                throw new XmlException("'&' is an unexpected token");
            }

            if (Interlocked.Increment(ref arrived) == MeetingSize)
            {
                everyoneArrived.SetResult();
            }

            if (MeetingSize > 1)
            {
                await everyoneArrived.Task.WaitAsync(TimeSpan.FromSeconds(30), cancellationToken);
            }

            slug ??= Path.GetFileNameWithoutExtension(sourcePath);
            var sha = await EpubConverterHash(sourcePath);
            return new ConversionResult(Manifest(slug, sha), Path.Combine(markdownRoot, slug));
        }
    }
}
