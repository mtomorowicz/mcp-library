using Library.Infrastructure.Markdown;

namespace Library.Infrastructure.Tests.Conversion;

public sealed class MarkdownNormaliserTests
{
    [Fact]
    public void Collapses_blank_runs_drops_empty_headings_and_keeps_fences_verbatim()
    {
        const string input = "# Title   \n\n\n\n##   \n\nText here  \n\\\n\n```python\n\n\nx = 1   \n\n\n```\n\n\n\nEnd\n\n\n";

        MarkdownNormaliser.Normalise(input).ShouldBe("# Title\n\nText here\n\n```python\n\n\nx = 1\n\n\n```\n\nEnd\n");
    }

    [Theory]
    [InlineData("```programlisting", "```")]
    [InlineData("```code-area", "```")]
    [InlineData("```python", "```python")]
    [InlineData("```Python", "```python")]
    [InlineData("``` {.python .numberLines}", "```python")]
    [InlineData("```", "```")]
    [InlineData("```code", "```")]
    [InlineData("``` tla", "```tla")]
    [InlineData("```tlaplus", "```tla")]
    [InlineData("``` {#listing-3 .programlisting .pluscal}", "```pluscal")]
    [InlineData("~~~~ language-zig", "~~~~zig")]
    [InlineData("1. ```code", "1. ```")]
    [InlineData("    ``` tla", "    ```tla")]
    [InlineData("> ```code", "> ```")]
    public void Keeps_only_real_languages_on_code_fences(string opener, string expected)
    {
        MarkdownNormaliser.Normalise(opener + "\nx\n```\n").ShouldBe(expected + "\nx\n```\n");
    }

    [Fact]
    public void Adds_a_title_heading_only_when_missing()
    {
        MarkdownNormaliser.EnsureTitleHeading("## Section\n\nBody\n", "3 Chapter").ShouldStartWith("# 3 Chapter\n\n## Section");
        MarkdownNormaliser.EnsureTitleHeading("# Already\n\nBody\n", "3 Chapter").ShouldBe("# Already\n\nBody\n");
        MarkdownNormaliser.EnsureTitleHeading("###  Section 18.  How I came\n\nBody\n", "Section 18. How I came").ShouldBe("# Section 18. How I came\n\nBody\n");
        MarkdownNormaliser.EnsureTitleHeading("## Part II\n\n### 3 Chapter\n\nBody\n", "3 Chapter").ShouldStartWith("# 3 Chapter\n\n## Part II\n\n### 3 Chapter");
    }

    [Fact]
    public void Front_matter_round_trips()
    {
        var front = new ChapterFrontMatter("my-book", 3, "3 Core: components", 1234, SkipIndex: false, SourcePages: null);

        var rendered = front.Render("# 3 Core\n\nBody\n");
        rendered.ShouldStartWith("---\nbook: my-book\nchapter: 3\n");
        rendered.ShouldNotContain("source_pages");
        rendered.ShouldNotContain("skip_index");

        var (parsed, body) = ChapterFrontMatter.Parse(rendered);
        parsed.ShouldBe(front);
        body.ShouldBe("# 3 Core\n\nBody\n");

        var skipped = new ChapterFrontMatter("my-book", 0, "Front matter", 10, SkipIndex: true, SourcePages: "1-4").Render("x");
        skipped.ShouldContain("skip_index: true");
        skipped.ShouldContain("source_pages: 1-4");
    }

    [Fact]
    public void Chapter_file_names_are_ordinal_plus_short_slug()
    {
        ChapterFiles.NameFor(3, "3 Core components: Large language models, prompting, and agents").ShouldBe("03-3-core-components.md");
        ChapterFiles.NameFor(0, "Front matter").ShouldBe("00-front-matter.md");
    }

    [Fact]
    public void A_fence_inside_a_longer_fence_is_code_and_stays_as_written()
    {
        const string input = "````markdown\n```programlisting\n\n\n# heading   \n```\n````\n\n\n\nAfter   \n";

        MarkdownNormaliser.Normalise(input).ShouldBe("````markdown\n```programlisting\n\n\n# heading\n```\n````\n\nAfter\n");
    }
}
