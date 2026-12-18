using System.Text;
using Library.Core.Model;
using Library.Web.Hosting;

namespace Library.Web.Tests;

public sealed class UploadNameTests
{
    [Theory]
    [InlineData("a<b>:c\"d|e?f*.epub", "abcdef.epub")]
    [InlineData("tab\there\0.epub", "tabhere.epub")]
    [InlineData("dots. . .", "dots.epub")]
    [InlineData("UPPER.EPUB", "UPPER.epub")]
    [InlineData("vol. 2", "vol. 2.epub")]
    [InlineData("", "book.epub")]
    [InlineData(null, "book.epub")]
    public void Names_are_reduced_to_what_every_file_system_takes(string? given, string expected) =>
        UploadName.Clean(given, BookFormat.Epub).ShouldBe(expected);

    [Fact]
    public void A_long_name_is_cut_between_characters()
    {
        var name = UploadName.Clean(new string('ż', 300) + ".pdf", BookFormat.Pdf);

        Encoding.UTF8.GetByteCount(name).ShouldBeLessThanOrEqualTo(240);
        name.ShouldEndWith("ż.pdf");
    }
}
