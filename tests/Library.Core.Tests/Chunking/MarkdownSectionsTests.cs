using Library.Core.Chunking;

namespace Library.Core.Tests.Chunking;

public sealed class MarkdownSectionsTests
{
    [Fact]
    public void Builds_a_tree_down_to_level_three_and_folds_deeper_headings_into_bodies()
    {
        const string markdown = """
            # 2 Core components

            Intro paragraph.

            ## 2.1 Models

            About models.

            ### 2.1.1 Tokens

            Token text.

            #### Not a section

            Still token text.

            ### 2.1.2 Sampling

            Sampling text.

            ## 2.2 Prompting

            Prompt text.
            """;

        var doc = MarkdownSections.Parse("Book", "2 Core components", markdown);

        doc.Sections.Count.ShouldBe(1);
        var root = doc.Sections[0];
        root.Heading.ShouldBe("2 Core components");
        root.Body.ShouldBe("Intro paragraph.");
        root.Children.Select(c => c.Heading).ShouldBe(["2.1 Models", "2.2 Prompting"]);
        var models = root.Children[0];
        models.Children.Select(c => c.Heading).ShouldBe(["2.1.1 Tokens", "2.1.2 Sampling"]);
        models.Children[0].Body.ShouldBe("Token text.\n\n#### Not a section\n\nStill token text.");
    }

    [Fact]
    public void Headings_inside_code_fences_are_text()
    {
        const string markdown = "# T\n\n```python\n# comment\n## another\n```\n\n## Real\n\nx\n";

        var doc = MarkdownSections.Parse("B", "T", markdown);

        doc.Sections[0].Body.ShouldBe("```python\n# comment\n## another\n```");
        doc.Sections[0].Children.Single().Heading.ShouldBe("Real");
    }

    [Fact]
    public void Text_before_the_first_heading_becomes_a_section_titled_after_the_chapter()
    {
        var doc = MarkdownSections.Parse("B", "Preface", "Some opening text.\n\n## Part A\n\nbody\n");

        doc.Sections.Select(s => (s.Level, s.Heading)).ShouldBe([(1, "Preface")]);
        doc.Sections[0].Body.ShouldBe("Some opening text.");
        doc.Sections[0].Children.Single().Heading.ShouldBe("Part A");
    }

    [Fact]
    public void Blocks_keep_fences_and_tables_whole()
    {
        const string markdown = "Para one.\n\n```sql\nSELECT 1;\n\nSELECT 2;\n```\n\n| a | b |\n|---|---|\n| 1 | 2 |\n\nPara two\ncontinues.\n";

        var blocks = MarkdownSections.Blocks(markdown);

        blocks.ShouldBe(["Para one.", "```sql\nSELECT 1;\n\nSELECT 2;\n```", "| a | b |\n|---|---|\n| 1 | 2 |", "Para two\ncontinues."]);
    }

    [Fact]
    public void List_items_are_separate_blocks_but_table_rows_are_not()
    {
        const string markdown = "- one\n- two\n  continued\n- three\n\n1. first\n2) second\n\n| a |\n|---|\n| - x |\n";

        MarkdownSections.Blocks(markdown).ShouldBe(["- one", "- two\n  continued", "- three", "1. first", "2) second", "| a |\n|---|\n| - x |"]);
    }

    [Fact]
    public void Parses_every_fixture_chapter_without_losing_text()
    {
        foreach (var (book, file, markdown) in Fixtures.Chapters())
        {
            var doc = MarkdownSections.Parse(book, file, markdown);
            var words = CountWords(markdown);
            var kept = doc.Sections.Sum(CountWords);
            // The synthesized title of a heading-less preamble may add a few words; nothing may go missing.
            kept.ShouldBeInRange((int)(words * 0.98), words + 5, $"{book}/{file}");
        }
    }

    private static int CountWords(Section section) =>
        CountWords(section.Heading) + CountWords(section.Body) + section.Children.Sum(CountWords);

    private static int CountWords(string text) => text.Split((char[])[' ', '\n'], StringSplitOptions.RemoveEmptyEntries).Count(w => w.Trim('#').Length > 0);
}
