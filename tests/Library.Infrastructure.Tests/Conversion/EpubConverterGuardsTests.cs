using Library.Infrastructure.Conversion;
using Library.Infrastructure.Conversion.Epub;

namespace Library.Infrastructure.Tests.Conversion;

// The end-to-end tests of these protections need pandoc, and CI does not run them; these need nothing.
public sealed class EpubConverterGuardsTests : IDisposable
{
    private readonly string root = Directory.CreateTempSubdirectory("epub-guards-").FullName;

    public void Dispose() => Directory.Delete(root, recursive: true);

    [Fact]
    public void Pandoc_is_run_so_that_it_reads_the_page_and_nothing_else()
    {
        var arguments = EpubConverter.PandocArguments("page.xhtml", "titles.lua");

        arguments[0].ShouldBe("--sandbox");
        arguments.Skip(1).Take(2).ShouldBe(["--lua-filter", "titles.lua"]);
        EpubConverter.NoTitles.ShouldContain("function Image(el) el.title = \"\"");
        EpubConverter.NoTitles.ShouldContain("function Link(el) el.title = \"\"");
        arguments[^1].ShouldBe("page.xhtml");
        arguments.ShouldNotContain(argument => argument.StartsWith("--extract-media", StringComparison.Ordinal));
        arguments.ShouldContain("gfm-raw_html");
    }

    [Theory]
    [InlineData("../images/dot.png", true)]
    [InlineData("../images/../images/dot.png", true)]
    [InlineData("../../outside/secret.png", false)]
    [InlineData("..\\..\\outside\\secret.png", false)]
    [InlineData("../images/missing.png", false)]
    public void Only_a_file_of_the_unpacked_book_is_a_picture_of_it(string source, bool found)
    {
        var scratch = Directory.CreateDirectory(Path.Combine(root, "book")).FullName;
        Directory.CreateDirectory(Path.Combine(scratch, "text"));
        Directory.CreateDirectory(Path.Combine(scratch, "images"));
        Directory.CreateDirectory(Path.Combine(root, "outside"));
        File.WriteAllText(Path.Combine(scratch, "images", "dot.png"), "dot");
        File.WriteAllText(Path.Combine(root, "outside", "secret.png"), "the-secret");

        (EpubConverter.PictureFile(scratch, "text", source) is not null).ShouldBe(found);
        EpubConverter.PictureFile(scratch, "text", Path.Combine(root, "outside", "secret.png")).ShouldBeNull();
    }

    [Theory]
    [InlineData("- ~~~/.config/old~~ is gone", "- \\~~~/.config/old~~ is gone")]
    [InlineData("- ~~~~~ x\n\nAfter.", "- \\~~~~~ x\n\nAfter.")]
    [InlineData("> 1. ~~~5 minutes~~ ten", "> 1. \\~~~5 minutes~~ ten")]
    [InlineData("```text\n~~~\nshown as code\n~~~\n```\n~~~ after", "```text\n~~~\nshown as code\n~~~\n```\n\\~~~ after")]
    [InlineData("a ~~struck~~ word and ~~~ inside a line", "a ~~struck~~ word and ~~~ inside a line")]
    public void A_line_of_pandoc_that_starts_with_tildes_is_text_and_not_a_code_block(string markdown, string expected)
    {
        var text = EpubConverter.NoTildeFences(markdown);

        text.ShouldBe(expected);
        var fence = default(Library.Core.Chunking.MarkdownFence);
        foreach (var line in text.Split('\n'))
        {
            fence.Read(line);
        }

        fence.IsOpen.ShouldBeFalse();
    }

    [Fact]
    public void A_book_that_takes_longer_than_its_time_is_given_up()
    {
        new ConversionDeadline(TimeSpan.FromMinutes(5)).Check();

        Should.Throw<InvalidDataException>(() => new ConversionDeadline(TimeSpan.FromTicks(-1)).Check()).Message.ShouldContain("longer than");
    }

    [Theory]
    [InlineData("pandoc", "pandoc,pdftotext", true)]
    [InlineData("pdftotext", " pandoc , PDFTOTEXT ", true)]
    [InlineData("marker_single", "pandoc,pdftotext", false)]
    [InlineData("pandoc", "", false)]
    [InlineData("pandoc", null, false)]
    public void A_tool_named_as_required_is_not_skipped_when_it_is_missing(string tool, string? required, bool expected)
    {
        ConverterFactAttribute.IsRequired(tool, required).ShouldBe(expected);
    }
}
