using Library.Core.Model;
using Library.Core.Tokenization;
using Library.Infrastructure.Conversion;
using Library.Infrastructure.Conversion.Pdf;
using Library.Infrastructure.Markdown;
using Microsoft.Extensions.Logging.Abstractions;

namespace Library.Infrastructure.Tests.Conversion;

public sealed class PdfResplitterTests : IDisposable
{
    // What marker writes for a small book: a title page, two numbered chapters with a picture, and an index.
    internal const string Marker = """
        {0}------------------------------------------------

        # Saving and Spending

        A small book about money.

        {1}------------------------------------------------

        # 1 Saving

        Putting money aside is the first habit, and the one the others rest on.

        ## 1.1 Why

        Because the roof will leak one day.

        ![](_page_1_Picture_2.jpeg)

        {2}------------------------------------------------

        # 2 Spending

        Spending less than comes in is the second habit.

        ## 2.1 How

        Write down every coin for a month.

        {3}------------------------------------------------

        # Index

        coin, 3
        roof, 2
        """;

    private readonly string root = Directory.CreateTempSubdirectory("resplit-test-").FullName;

    private static PdfResplitter Resplitter => new(new BgeM3TokenCounter(), NullLogger<PdfResplitter>.Instance);

    /// <summary>A PDF book as an older version cut it: one chapter for the whole text.</summary>
    internal static string WriteOldBook(string markdownRoot, string slug, string marker = Marker, bool keepMarkerOutput = true)
    {
        var directory = Directory.CreateDirectory(Path.Combine(markdownRoot, slug)).FullName;
        if (keepMarkerOutput)
        {
            File.WriteAllText(Path.Combine(directory, "_marker.md"), marker.ReplaceLineEndings("\n"));
            File.WriteAllText(Path.Combine(directory, "_marker_meta.json"), "{}");
        }

        Directory.CreateDirectory(Path.Combine(directory, "assets"));
        File.WriteAllBytes(Path.Combine(directory, "assets", "_page_1_Picture_2.jpeg"), [0xFF, 0xD8, 0xFF, 0xD9]);
        File.WriteAllText(Path.Combine(directory, "01-text.md"), "# Text\n\nEverything in one chapter.\n");
        BookManifestFile.Write(directory, new BookManifest(
            new BookMetadata(slug, "Saving and Spending", ["A. Thrifty"], 1921, "nl", "9780000000002", "saving.pdf", "sha-of-the-pdf") { Description = "Typed in by hand." },
            BookFormat.Pdf,
            "marker 1.0",
            new DateTimeOffset(2026, 12, 1, 0, 0, 0, TimeSpan.Zero),
            [new ConvertedChapter(1, "Text", "01-text.md", 9, false, "1-4")]));
        return directory;
    }

    [Fact]
    public async Task A_book_is_cut_again_from_marker_s_output_and_keeps_what_is_its_own()
    {
        var directory = WriteOldBook(root, "saving-and-spending");

        var report = (await Resplitter.ResplitAsync(root, null, dryRun: false, CancellationToken.None)).Single();

        report.ShouldSatisfyAllConditions(
            r => r.Outcome.ShouldBe(ResplitOutcome.Recut),
            r => r.ChaptersBefore.ShouldBe(1),
            r => r.ChaptersAfter.ShouldBe(4),
            r => r.Detail.ShouldBe("1 chapters become 4"));
        var manifest = BookManifestFile.Read(Path.Combine(directory, "book.json"));
        manifest.Chapters.Select(c => (c.Ordinal, c.Title, c.SkipIndex, c.SourcePages)).ShouldBe([
            (0, "Front matter", true, "1"), (1, "1 Saving", false, "2"), (2, "2 Spending", false, "3"), (3, "Index", true, "4"),
        ]);

        // The book's own details are the ones in book.json, a language corrected by hand included.
        manifest.Book.ShouldSatisfyAllConditions(
            b => b.Language.ShouldBe("nl"),
            b => b.Authors.ShouldBe(["A. Thrifty"]),
            b => b.Isbn.ShouldBe("9780000000002"),
            b => b.SourceSha256.ShouldBe("sha-of-the-pdf"),
            b => b.Description.ShouldBe("Typed in by hand."));
        manifest.Converter.ShouldBe("marker 1.0");
        manifest.ConvertedAt.ShouldBeGreaterThan(new DateTimeOffset(2026, 12, 2, 0, 0, 0, TimeSpan.Zero));
        manifest.Warnings.ShouldBe(ConversionWarnings.ForChapters(manifest.Chapters));
        manifest.Warnings.ShouldNotBeNull().ShouldNotBeEmpty();

        // The old chapter file is gone, the new ones are there, and what marker made is carried over.
        Directory.EnumerateFiles(directory).Select(Path.GetFileName).Order(StringComparer.Ordinal).ShouldBe([
            "00-front-matter.md", "01-1-saving.md", "02-2-spending.md", "03-index.md", "_marker.md", "_marker_meta.json", "book.json",
        ]);
        File.ReadAllBytes(Path.Combine(directory, "assets", "_page_1_Picture_2.jpeg")).ShouldBe([0xFF, 0xD8, 0xFF, 0xD9]);
        var (front, body) = ChapterFrontMatter.Parse(await File.ReadAllTextAsync(Path.Combine(directory, "01-1-saving.md")));
        front.ShouldNotBeNull().Book.ShouldBe("saving-and-spending");
        body.ShouldStartWith("# 1 Saving");
        body.ShouldContain("![](assets/_page_1_Picture_2.jpeg)");
        body.ShouldNotContain("Spending less");
        Directory.Exists(Path.Combine(root, ".staging", "saving-and-spending")).ShouldBeFalse();
    }

    [Fact]
    public async Task A_book_whose_chapters_come_out_the_same_is_not_touched_and_a_dry_run_writes_nothing()
    {
        var directory = WriteOldBook(root, "saving-and-spending");
        var manifestPath = Path.Combine(directory, "book.json");
        var before = await File.ReadAllTextAsync(manifestPath);

        var planned = (await Resplitter.ResplitAsync(root, null, dryRun: true, CancellationToken.None)).Single();

        planned.Outcome.ShouldBe(ResplitOutcome.Planned);
        planned.Detail.ShouldBe("1 chapters become 4");
        (await File.ReadAllTextAsync(manifestPath)).ShouldBe(before);
        File.Exists(Path.Combine(directory, "01-text.md")).ShouldBeTrue();

        (await Resplitter.ResplitAsync(root, null, dryRun: false, CancellationToken.None)).Single().Outcome.ShouldBe(ResplitOutcome.Recut);
        var written = await File.ReadAllTextAsync(manifestPath);

        var again = (await Resplitter.ResplitAsync(root, null, dryRun: false, CancellationToken.None)).Single();

        again.ShouldBe(new ResplitReport("saving-and-spending", ResplitOutcome.Unchanged, 4, 4));
        (await File.ReadAllTextAsync(manifestPath)).ShouldBe(written);
        (await Resplitter.ResplitAsync(root, null, dryRun: true, CancellationToken.None)).Single().Outcome.ShouldBe(ResplitOutcome.Unchanged);

        // A chapter somebody edited is put back: the files are what marker's output and the rules give.
        await File.AppendAllTextAsync(Path.Combine(directory, "02-2-spending.md"), "\nA line added by hand.\n");
        var edited = (await Resplitter.ResplitAsync(root, null, dryRun: false, CancellationToken.None)).Single();
        edited.Outcome.ShouldBe(ResplitOutcome.Recut);
        edited.Detail.ShouldBe("the same 4 chapters, with text that differs");

        // So is a chapter that somebody took out of the search in book.json, and the run says that this is what changes.
        var manifest = BookManifestFile.Read(manifestPath);
        BookManifestFile.Write(directory, manifest with { Chapters = [.. manifest.Chapters.Select(c => c.Ordinal == 2 ? c with { SkipIndex = true } : c)] });
        var flagged = (await Resplitter.ResplitAsync(root, null, dryRun: false, CancellationToken.None)).Single();
        flagged.Detail.ShouldBe("1 of 4 chapters change between searched and not searched");
        BookManifestFile.Read(manifestPath).Chapters.Single(c => c.Ordinal == 2).SkipIndex.ShouldBeFalse();
    }

    [Fact]
    public async Task A_slug_in_book_json_that_is_a_path_is_not_followed()
    {
        var markdownRoot = Directory.CreateDirectory(Path.Combine(root, "data", "md")).FullName;
        var raw = Directory.CreateDirectory(Path.Combine(root, "data", "raw")).FullName;
        await File.WriteAllTextAsync(Path.Combine(raw, "precious.pdf"), "the only copy");
        var directory = WriteOldBook(markdownRoot, "saving-and-spending");
        var manifest = BookManifestFile.Read(Path.Combine(directory, "book.json"));
        BookManifestFile.Write(directory, manifest with { Book = manifest.Book with { Slug = "../../raw" } });

        var report = (await Resplitter.ResplitAsync(markdownRoot, null, dryRun: false, CancellationToken.None)).Single();

        report.Outcome.ShouldBe(ResplitOutcome.Recut);
        (await File.ReadAllTextAsync(Path.Combine(raw, "precious.pdf"))).ShouldBe("the only copy");
        BookManifestFile.Read(Path.Combine(directory, "book.json")).Chapters.Count.ShouldBe(4);
        File.Exists(Path.Combine(directory, "01-1-saving.md")).ShouldBeTrue();
    }

    [Fact]
    public void A_book_folder_that_cannot_be_replaced_stays_as_it_was()
    {
        var directory = WriteOldBook(root, "saving-and-spending");
        var before = Directory.EnumerateFiles(directory, "*", SearchOption.AllDirectories).Select(f => Path.GetRelativePath(directory, f)).Order(StringComparer.Ordinal).ToList();

        // The new folder is not there to be moved in, which is as far as a replacement can get before it fails.
        Should.Throw<IOException>(() => BookOutput.Commit(Path.Combine(root, ".staging", "saving-and-spending"), directory));

        Directory.EnumerateFiles(directory, "*", SearchOption.AllDirectories).Select(f => Path.GetRelativePath(directory, f)).Order(StringComparer.Ordinal).ShouldBe(before);
        Directory.Exists(Path.Combine(root, ".staging", "saving-and-spending.replaced")).ShouldBeFalse();
    }

    [Fact]
    public void A_book_folder_is_replaced_whole_and_nothing_of_the_old_one_is_left_behind()
    {
        var directory = WriteOldBook(root, "saving-and-spending");
        var staging = BookOutput.Stage(root, "saving-and-spending");
        File.WriteAllText(Path.Combine(staging, "new.md"), "# New\n");

        BookOutput.Commit(staging, directory);

        Directory.EnumerateFileSystemEntries(directory).Select(Path.GetFileName).ShouldBe(["new.md"]);
        Directory.EnumerateFileSystemEntries(Path.Combine(root, ".staging")).ShouldBeEmpty();
    }

    [Fact]
    public async Task Only_pdf_books_with_marker_s_output_are_cut_and_the_others_say_why_not()
    {
        WriteOldBook(root, "saving-and-spending");
        WriteOldBook(root, "an-early-pdf", keepMarkerOutput: false);
        var epub = Directory.CreateDirectory(Path.Combine(root, "an-epub")).FullName;
        BookManifestFile.Write(epub, new BookManifest(
            new BookMetadata("an-epub", "An EPUB", ["B. Writer"], 2000, "en", null, "an.epub", "sha-of-the-epub"),
            BookFormat.Epub, "pandoc 3.14", DateTimeOffset.UnixEpoch, [new ConvertedChapter(1, "One", "01-one.md", 9, false, null)]));

        var all = await Resplitter.ResplitAsync(root, null, dryRun: false, CancellationToken.None);

        all.Select(r => (r.Slug, r.Outcome)).ShouldBe([("an-early-pdf", ResplitOutcome.NoMarkerOutput), ("saving-and-spending", ResplitOutcome.Recut)]);
        all[0].Detail.ShouldBe("no _marker.md beside the chapters; convert the PDF again with --force");
        File.Exists(Path.Combine(root, "an-early-pdf", "01-text.md")).ShouldBeTrue();

        var named = await Resplitter.ResplitAsync(root, ["AN-EPUB", "nowhere", "saving-and-spending"], dryRun: false, CancellationToken.None);

        named.Select(r => (r.Slug, r.Outcome)).ShouldBe([
            ("AN-EPUB", ResplitOutcome.Failed), ("nowhere", ResplitOutcome.Failed), ("saving-and-spending", ResplitOutcome.Unchanged),
        ]);
        named[0].Detail.ShouldBe("not a PDF; an EPUB is cut again with convert --force");
        named[1].Detail.ShouldBe("no such book under md/");
    }

    [Fact]
    public async Task A_book_whose_marker_output_is_empty_fails_alone_and_keeps_its_chapters()
    {
        var empty = WriteOldBook(root, "an-empty-one", marker: "\n\n");
        WriteOldBook(root, "saving-and-spending");

        var reports = await Resplitter.ResplitAsync(root, null, dryRun: false, CancellationToken.None);

        reports.Select(r => (r.Slug, r.Outcome)).ShouldBe([("an-empty-one", ResplitOutcome.Failed), ("saving-and-spending", ResplitOutcome.Recut)]);
        File.Exists(Path.Combine(empty, "01-text.md")).ShouldBeTrue();
    }

    public void Dispose() => Directory.Delete(root, recursive: true);
}
