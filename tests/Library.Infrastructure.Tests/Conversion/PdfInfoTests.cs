using Library.Infrastructure.Conversion.Pdf;

namespace Library.Infrastructure.Tests.Conversion;

public sealed class PdfInfoTests
{
    [Fact]
    public void Reads_the_title_of_the_fixture()
    {
        var (title, _) = PdfInfo.Read(Path.Combine(Fixtures.Root, "pdf", "sample-book.pdf"));

        title.ShouldBe("Sample Book for Converter Tests");
    }

    [Fact]
    public void Decodes_utf16_hex_strings_and_escaped_literals()
    {
        var path = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName() + ".pdf");
        try
        {
            File.WriteAllBytes(path, "%PDF-1.4\n1 0 obj << /Title <FEFF00480065006C006C006F> /Author (O\\(Brien\\) \\101) >> endobj\n"u8.ToArray());

            var (title, author) = PdfInfo.Read(path);

            title.ShouldBe("Hello");
            author.ShouldBe("O(Brien) A");
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void Humanises_file_names_when_there_is_no_title()
    {
        MarkerConverter.Humanise("Inside_AI").ShouldBe("Inside AI");
        MarkerConverter.Humanise("some-book_v2").ShouldBe("some book v2");
    }

    [Theory]
    [InlineData("C# in Depth, Fourth Edition / v2", "C# in Depth, Fourth Edition")]
    [InlineData("Fabulous Adventures - MEAP v10", "Fabulous Adventures")]
    [InlineData("Grokking Algorithms v1.2", "Grokking Algorithms")]
    [InlineData("Python 3 Essentials", "Python 3 Essentials")]
    [InlineData("v2", "v2")]
    public void The_publisher_build_marker_is_cut_from_the_info_title(string raw, string expected)
    {
        PdfInfo.CleanTitle(raw).ShouldBe(expected);
    }
}
