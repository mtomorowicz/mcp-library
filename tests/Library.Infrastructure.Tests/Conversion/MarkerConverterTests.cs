using System.Text.RegularExpressions;
using Library.Core.Abstractions;
using Library.Core.Model;
using Library.Core.Tokenization;
using Library.Infrastructure.Conversion;
using Library.Infrastructure.Conversion.Pdf;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace Library.Infrastructure.Tests.Conversion;

/// <summary>Runs only where marker is installed, in practice inside the ingest container.</summary>
[Trait("Category", "Converter")]
public sealed partial class MarkerConverterTests : IDisposable
{
    private readonly string root = Directory.CreateTempSubdirectory("pdf-convert-").FullName;

    [ConverterFact("marker_single")]
    public async Task Converts_the_sample_pdf_into_two_chapters_and_an_index()
    {
        var converter = Converter();

        // The sample's Info title is the same text; passing it as an override exercises the path convert --title takes.
        var result = await converter.ConvertAsync(Path.Combine(Fixtures.Root, "pdf", "sample-book.pdf"), root, new BookOverrides(Title: "Sample Book for Converter Tests"), CancellationToken.None);

        result.Manifest.Format.ShouldBe(BookFormat.Pdf);
        result.Manifest.Book.Title.ShouldBe("Sample Book for Converter Tests");
        result.Manifest.Book.Slug.ShouldBe("sample-book-for-converter-tests");
        result.Manifest.Chapters.Select(c => (c.Ordinal, c.SkipIndex)).ShouldBe([(1, false), (2, false), (3, true)]);
        result.Manifest.Chapters[0].SourcePages.ShouldBe("1-2");
        File.Exists(Path.Combine(result.Directory, "book.json")).ShouldBeTrue();

        // resplit cuts the same way: a book just converted has nothing to change.
        var resplit = await new PdfResplitter(new BgeM3TokenCounter(), NullLogger<PdfResplitter>.Instance).ResplitAsync(root, null, dryRun: false, CancellationToken.None);
        resplit.Single().Outcome.ShouldBe(ResplitOutcome.Unchanged);
    }

    [ConverterFact("marker_single_threads")]
    public async Task Keeps_pictures_and_drawings_as_images_and_tables_and_listings_as_text()
    {
        var converter = Converter(new ConversionOptions { MarkerPath = "marker_single_threads" });

        var result = await converter.ConvertAsync(Path.Combine(Fixtures.Root, "pdf", "figures.pdf"), root, manual: null, CancellationToken.None);

        var markdown = string.Join('\n', result.Manifest.Chapters.Select(c => File.ReadAllText(Path.Combine(result.Directory, c.RelativePath))));
        var images = ImageLink().Matches(markdown).Select(m => m.Groups["file"].Value).ToList();
        images.Count.ShouldBe(8);
        images.ShouldAllBe(file => File.Exists(Path.Combine(result.Directory, file)));

        // Each figure stands between the text above it and its caption.
        string[] inOrder = ["nothing in it to read", images[0], "Figure 1.1", "The text goes on", "not between the paragraphs", images[1], "Figure 2.1", "A table is drawn", "3 Edges", images[3], "Figure 3.2",
            "4 Captions beside", images[4], "A row of labels", images[5], "Figure 4.2", images[6], images[7], "Figure 5.1", "Figure 5.2", "closes the book"];
        var positions = inOrder.Select(text => markdown.IndexOf(text, StringComparison.Ordinal)).ToList();
        positions.ShouldAllBe(position => position >= 0);
        positions.ShouldBeInOrder();

        markdown.ShouldNotContain("Fermentation");
        markdown.ShouldContain("expects to find it");
        markdown.ShouldContain("Figure 3.1");
        markdown.ShouldContain("Riesling");
        markdown.ShouldContain("def ripeness");

        // A picture that is cut off leaves the labels behind the cut as scraps of text.
        ImageLink().Replace(Between("to the last of them.", "A row of labels"), "").Trim()
            .ShouldBe("Figure 4.1: The soils of an estate. The caption has several lines, and beside each of them stands a part of the drawing that belongs to the picture and not to the caption.");
        Between($"({images[5]})", "Figure 4.2").Trim().ShouldBeEmpty();
        Between($"({images[7]})", "Figure 5.1: From the grape to the must").Trim().ShouldBeEmpty();

        string Between(string from, string to)
        {
            var start = markdown.IndexOf(from, StringComparison.Ordinal) + from.Length;
            var end = markdown.IndexOf(to, start, StringComparison.Ordinal);
            end.ShouldBeGreaterThan(0, $"\"{to}\" does not follow \"{from}\"");
            return markdown[start..end];
        }
    }

    [ConverterFact("pdftotext")]
    public async Task Probe_reads_the_isbns_and_the_latest_copyright_year_from_the_copyright_page()
    {
        var probe = await Converter().ProbeAsync(Path.Combine(Fixtures.Root, "pdf", "isbn-copyright.pdf"), CancellationToken.None);

        probe.Isbns.ShouldBe(["9798990000001", "9789900000006"]);
        probe.Year.ShouldBe(2031);
        // An ISBN identifies the book, so the file name stands in for the missing Info title.
        probe.Title.ShouldBe("isbn copyright");
        probe.Authors.ShouldBeEmpty();
    }

    [ConverterFact("pdftotext")]
    public async Task Probe_of_a_pdf_without_isbn_or_info_title_has_no_title_so_the_file_needs_metadata()
    {
        var probe = await Converter().ProbeAsync(Path.Combine(Fixtures.Root, "pdf", "no-metadata.pdf"), CancellationToken.None);

        probe.Isbns.ShouldBeEmpty();
        probe.Title.ShouldBeNull();
        probe.Year.ShouldBeNull();
    }

    [GeneratedRegex(@"!\[[^\]]*\]\((?<file>assets/[^)]+)\)")]
    private static partial Regex ImageLink();

    private static MarkerConverter Converter(ConversionOptions? options = null)
    {
        var runner = new ProcessRunner(NullLogger<ProcessRunner>.Instance);
        return new MarkerConverter(runner, new PdfText(runner, NullLogger<PdfText>.Instance), new BgeM3TokenCounter(), Options.Create(options ?? new ConversionOptions()), NullLogger<MarkerConverter>.Instance);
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
