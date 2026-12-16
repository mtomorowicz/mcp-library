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
public sealed class MarkerConverterTests : IDisposable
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

    private static MarkerConverter Converter()
    {
        var runner = new ProcessRunner(NullLogger<ProcessRunner>.Instance);
        return new MarkerConverter(runner, new PdfText(runner, NullLogger<PdfText>.Instance), new BgeM3TokenCounter(), Options.Create(new ConversionOptions()), NullLogger<MarkerConverter>.Instance);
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
