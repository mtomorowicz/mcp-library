using Library.Core.Chunking;

namespace Library.Core.Tests.Chunking;

public sealed class MarkdownSyntaxTests
{
    [Theory]
    [InlineData("## Why C#", 2, "Why C#")]
    [InlineData("# F#", 1, "F#")]
    [InlineData("## Programming F# today", 2, "Programming F# today")]
    [InlineData("## Closed ##", 2, "Closed")]
    [InlineData("### Closed with spaces ###   ", 3, "Closed with spaces")]
    [InlineData("## Issue #42", 2, "Issue #42")]
    public void A_closing_run_of_hashes_needs_a_space_before_it(string line, int level, string title)
    {
        MarkdownSections.HeadingOf(line).ShouldBe(new MarkdownHeading(level, title));
    }

    [Theory]
    [InlineData("#hashtag")]
    [InlineData("####### seven")]
    [InlineData("text # not a heading")]
    [InlineData("")]
    public void Lines_that_are_not_headings(string line)
    {
        MarkdownSections.HeadingOf(line).ShouldBeNull();
    }

    [Fact]
    public void A_longer_fence_holds_a_shorter_one()
    {
        const string markdown = "# Chapter\n\n````markdown\n```python\n# load the data\n```\n````\n\n## Next\n\nText.";

        var doc = MarkdownSections.Parse("Book", "Chapter", markdown);

        var root = doc.Sections.ShouldHaveSingleItem();
        root.Children.Select(c => c.Heading).ShouldBe(["Next"]);
        root.Body.ShouldBe("````markdown\n```python\n# load the data\n```\n````");
        MarkdownSections.Blocks(root.Body).ShouldHaveSingleItem();
    }

    [Fact]
    public void A_tilde_fence_holds_backticks_and_a_fence_with_an_info_string_does_not_close()
    {
        const string markdown = "# Chapter\n\n~~~\n```\n# not a heading\n~~~\n\n```text\n```python\n# still code\n```\n\n## Real\n";

        var doc = MarkdownSections.Parse("Book", "Chapter", markdown);

        doc.Sections.ShouldHaveSingleItem().Children.Select(c => c.Heading).ShouldBe(["Real"]);
    }

    [Theory]
    [InlineData("```", true)]
    [InlineData("```python", true)]
    [InlineData("   ~~~~", true)]
    [InlineData("    ```", true)]
    [InlineData("1. ```code", true)]
    [InlineData("10) ~~~", true)]
    [InlineData("> ```", true)]
    [InlineData("  - > ```tla", true)]
    [InlineData("- text ```", false)]
    [InlineData("1.```", false)]
    [InlineData("--- ```", false)]
    [InlineData("- ~~~/.config/old~~ is gone", false)]
    [InlineData("> ~~~5 minutes~~ ten minutes", false)]
    [InlineData("~~~ text", true)]
    [InlineData("``", false)]
    [InlineData("```inline``` code", false)]
    [InlineData("text ```", false)]
    public void Recognises_fence_lines(string line, bool expected)
    {
        MarkdownFence.IsFenceLine(line).ShouldBe(expected);
    }

    [Theory]
    [InlineData("```js\n/**\n * ```js\n * foo();\n * ```\n */\nfunction foo() {}\n```", 6)]
    [InlineData("```python\ndef f():\n    \"\"\"\n    ```python\n    f()\n    ```\n    \"\"\"\n```", 6)]
    [InlineData("```diff\n- ```\n+ ```\n context\n```", 3)]
    [InlineData("```text\n> ```\n> quoted\n> ```\n```", 3)]
    [InlineData("1. ```\n   code\n   > ```\n   more\n   ```", 3)]
    public void A_fence_the_code_itself_shows_does_not_close_the_block(string markdown, int codeLines)
    {
        var fence = default(MarkdownFence);
        var code = 0;
        foreach (var line in markdown.Split('\n'))
        {
            code += !fence.Read(line) && fence.IsOpen ? 1 : 0;
        }

        code.ShouldBe(codeLines);
        fence.IsOpen.ShouldBeFalse();
    }

    [Fact]
    public void A_block_in_a_quotation_that_nothing_closes_ends_with_the_quotation()
    {
        var fence = default(MarkdownFence);
        var code = new List<string>();
        foreach (var line in new[] { "> ```", "> code", ">", "> more", "", "Prose after the quotation.", "", "```", "next", "```" })
        {
            if (!fence.Read(line) && fence.IsOpen)
            {
                code.Add(line);
            }
        }

        code.ShouldBe(["> code", ">", "> more", "", "next"]);
        fence.IsOpen.ShouldBeFalse();
    }

    [Fact]
    public void A_block_inside_a_list_or_a_quotation_opens_and_closes_like_any_other()
    {
        // As pandoc writes them: the closing fence stands behind the indent of the item, not behind its marker.
        string[] lines = ["1. ```", "   x = 1", "   ```", "", "2.  two", "", "    ``` tla", "    a == b", "    ```", "", "> ```", "> q", "> ```", "", "after"];
        var fence = default(MarkdownFence);
        var code = new List<string>();
        foreach (var line in lines)
        {
            if (!fence.Read(line) && fence.IsOpen)
            {
                code.Add(line);
            }
        }

        code.ShouldBe(["   x = 1", "    a == b", "> q"]);
        fence.IsOpen.ShouldBeFalse();
    }

    [Fact]
    public void A_block_is_a_fence_when_its_first_line_is()
    {
        MarkdownSections.IsFence("```python\nx = 1\n```").ShouldBeTrue();
        MarkdownSections.IsFence("Text\n```\ncode\n```").ShouldBeFalse();
    }

    [Fact]
    public void A_fence_closes_only_on_its_own_marker_at_least_as_long()
    {
        var fence = default(MarkdownFence);

        fence.Read("````").ShouldBeTrue();
        fence.Read("```").ShouldBeFalse();
        fence.Read("~~~~").ShouldBeFalse();
        fence.Read("````js").ShouldBeFalse();
        fence.IsOpen.ShouldBeTrue();
        fence.Read("`````").ShouldBeTrue();
        fence.IsOpen.ShouldBeFalse();
    }
}
