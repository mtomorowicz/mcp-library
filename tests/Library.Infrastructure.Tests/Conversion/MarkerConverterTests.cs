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
        var converter = new MarkerConverter(
            new ProcessRunner(NullLogger<ProcessRunner>.Instance),
            new BgeM3TokenCounter(),
            Options.Create(new ConversionOptions()),
            NullLogger<MarkerConverter>.Instance);

        var result = await converter.ConvertAsync(Path.Combine(Fixtures.Root, "pdf", "sample-book.pdf"), root, null, CancellationToken.None);

        result.Manifest.Format.ShouldBe(BookFormat.Pdf);
        result.Manifest.Book.Title.ShouldBe("Sample Book for Converter Tests");
        result.Manifest.Chapters.Select(c => (c.Ordinal, c.SkipIndex)).ShouldBe([(1, false), (2, false), (3, true)]);
        result.Manifest.Chapters[0].SourcePages.ShouldBe("1-2");
        File.Exists(Path.Combine(result.Directory, "book.json")).ShouldBeTrue();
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
