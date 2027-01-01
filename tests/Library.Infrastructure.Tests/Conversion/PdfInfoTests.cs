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

    [Theory]
    // A bookmark comes first in the file and has a /Title of its own.
    [InlineData("3 0 obj << /Title (Cover) /Parent 2 0 R /Dest [4 0 R /Fit] >> endobj\n5 0 obj << /Title (The Real Book) /Author (A. Writer) /Producer (x) >> endobj\ntrailer << /Root 1 0 R /Info 5 0 R >>", "The Real Book", "A. Writer")]
    // The information dictionary has no title: a bookmark is not one.
    [InlineData("3 0 obj << /Title (Chapter 1) /Parent 2 0 R >> endobj\n5 0 obj << /Producer (x) /Author (A. Writer) >> endobj\ntrailer << /Info 5 0 R >>", null, "A. Writer")]
    // Saved twice: the later trailer and the later copy of the object count.
    [InlineData("5 0 obj << /Title (Draft) >> endobj\ntrailer << /Info 5 0 R >>\n15 0 obj << /Title (Not this one) >> endobj\n7 0 obj << /Title (Final) >> endobj\ntrailer << /Info 7 0 R >>", "Final", null)]
    [InlineData("5 0 obj << /Title (Old) >> endobj\ntrailer << /Info 5 0 R >>\n5 0 obj << /Title (New) >> endobj\ntrailer << /Info 5 0 R >>", "New", null)]
    // Brackets in pairs are part of the text; an escaped one is too.
    [InlineData("5 0 obj << /Title (Programming (2nd Edition) in C) /Author (A \\) B) >> endobj\ntrailer << /Info 5 0 R >>", "Programming (2nd Edition) in C", "A ) B")]
    // A dictionary where a string belongs is no title.
    [InlineData("5 0 obj << /Title << /Nested (x) >> /Author <41 2E 20 57> >> endobj\ntrailer << /Info 5 0 R >>", null, "A. W")]
    // The dictionary is packed away where a byte scan cannot see it: the first title in the file, as before.
    [InlineData("3 0 obj << /Title (Only Visible Title) >> endobj\ntrailer << /Info 9 0 R >>", "Only Visible Title", null)]
    public void The_title_comes_from_the_information_dictionary_not_from_a_bookmark(string body, string? title, string? author)
    {
        var path = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName() + ".pdf");
        try
        {
            File.WriteAllText(path, "%PDF-1.4\n1 0 obj << /Type /Catalog /Outlines 2 0 R >> endobj\n" + body + "\n%%EOF\n", System.Text.Encoding.Latin1);

            PdfInfo.Read(path).ShouldBe((title, author));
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

    [Fact]
    public void A_file_of_titles_that_are_never_closed_is_read_in_little_time()
    {
        var folder = Directory.CreateTempSubdirectory("pdfinfo-").FullName;
        try
        {
            Growth.ShouldBeLinear(700, size =>
            {
                var path = Path.Combine(folder, $"{size}.pdf");
                File.WriteAllText(path, "%PDF-1.7\n" + string.Concat(Enumerable.Repeat("/Title(never closed ", size)));
                return () => PdfInfo.Read(path).Title.ShouldBeNull();
            });
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }
}
