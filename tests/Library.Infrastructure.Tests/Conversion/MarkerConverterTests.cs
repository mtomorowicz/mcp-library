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

        var result = await converter.ConvertAsync(Path.Combine(Fixtures.Root, "pdf", "sample-book.pdf"), root, null, CancellationToken.None);

        result.Manifest.Format.ShouldBe(BookFormat.Pdf);
        result.Manifest.Book.Title.ShouldBe("Sample Book for Converter Tests");
        result.Manifest.Chapters.Select(c => (c.Ordinal, c.SkipIndex)).ShouldBe([(1, false), (2, false), (3, true)]);
        result.Manifest.Chapters[0].SourcePages.ShouldBe("1-2");
        File.Exists(Path.Combine(result.Directory, "book.json")).ShouldBeTrue();
    }

    [ConverterFact("pdftotext")]
    public async Task Probe_reads_the_isbns_from_the_copyright_page_and_recovers_the_title_when_the_info_dictionary_has_none()
    {
        var probe = await Converter().ProbeAsync(Path.Combine(Fixtures.Root, "pdf", "isbn-copyright.pdf"), CancellationToken.None);

        probe.Isbns.ShouldBe(["9798990000001", "9789900000006"]);
        // No ISBN is needed for the title here, so the first-page pass is not used and the title comes from the file name.
        probe.Title.ShouldBe("isbn copyright");
        probe.Authors.ShouldBeEmpty();
    }

    [ConverterFact("pdftotext")]
    public async Task Probe_of_a_pdf_without_isbn_or_info_title_takes_the_first_title_like_line()
    {
        var probe = await Converter().ProbeAsync(Path.Combine(Fixtures.Root, "pdf", "sample-book.pdf"), CancellationToken.None);

        probe.Isbns.ShouldBeEmpty();
        probe.Title.ShouldBe("Sample Book for Converter Tests");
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
