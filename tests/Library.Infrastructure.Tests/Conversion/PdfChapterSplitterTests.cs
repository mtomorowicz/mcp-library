using Library.Infrastructure.Conversion.Pdf;

namespace Library.Infrastructure.Tests.Conversion;

public sealed class PdfChapterSplitterTests
{
    private static string FixtureMarkdown => File.ReadAllText(Path.Combine(Fixtures.Root, "pdf", "sample-book.marker.md"));

    [Fact]
    public void Page_separators_become_page_numbers()
    {
        var lines = MarkerOutput.ReadLines("{0}------------------------------------------------\n\n## 1 A\n\ntext\n{1}----\nmore\n");

        lines.ShouldNotContain(l => l.Text.StartsWith('{'));
        lines.Single(l => l.Text == "## 1 A").Page.ShouldBe(1);
        lines.Single(l => l.Text == "more").Page.ShouldBe(2);
    }

    [Fact]
    public void Splits_marker_output_of_the_sample_book_into_numbered_chapters()
    {
        var chapters = PdfChapterSplitter.Split(MarkerOutput.ReadLines(FixtureMarkdown));

        chapters.Select(c => (c.Ordinal, c.Title, c.SkipIndex)).ShouldBe(
            [(1, "1 Feature Stores", false), (2, "2 Retrieval", false), (3, "Index", true)]);
        chapters[0].SourcePages.ShouldBe("1-2");
        chapters[1].SourcePages.ShouldBe("3");
        chapters[0].Markdown.ShouldStartWith("# 1 Feature Stores");
        chapters[0].Markdown.ShouldContain("\n## 1.1 Why a feature store\n");
        chapters[0].Markdown.ShouldContain("\n## 1.1.1 Online and offline paths\n");
        chapters[0].Markdown.ShouldNotContain("{0}");
        chapters[1].Markdown.ShouldContain("two-tower");
    }

    [Fact]
    public void Contents_entries_rendered_as_headings_are_not_chapters()
    {
        const string markdown = """
            ## Praise for this book

            Lovely.

            ## contents

            ## PART 1

            ## GETTING STARTED .......................... 1

            ## 1 Survival of the sharpest 3

            ## 1.1 An evolving language 3

            ## 2 Generics 25

            ## 3

            ## Writing asynchronous code 50

            ## foreword

            A word before.

            ## Survival of the sharpest

            ## This chapter covers

            Body one.

            ## 1.1 An evolving language

            Text.

            ## 2 Generics

            Body two.

            ## 3 Writing asynchronous code

            Body three.

            ## index

            a, 1
            """;

        var chapters = PdfChapterSplitter.Split(MarkerOutput.ReadLines(markdown));

        chapters.Select(c => (c.Ordinal, c.Title, c.SkipIndex)).ShouldBe(
        [
            (0, "Front matter", true),
            (1, "1 Survival of the sharpest", false),
            (2, "2 Generics", false),
            (3, "3 Writing asynchronous code", false),
            (4, "index", true),
        ]);
        chapters[0].Markdown.ShouldContain("1 Survival of the sharpest 3");
        chapters[0].Markdown.ShouldContain("A word before.");
    }

    [Fact]
    public void A_numbered_heading_with_a_page_number_and_no_body_is_a_contents_entry_even_without_a_contents_heading()
    {
        const string markdown = """
            ## 1 Survival of the sharpest 3

            ## 2 Generics 25

            ## 1 Survival of the sharpest

            ## This chapter covers

            Body one, long enough to be a chapter when the stub above is not.

            ## 2 Generics

            Body two.
            """;

        var chapters = PdfChapterSplitter.Split(MarkerOutput.ReadLines(markdown));

        chapters.Select(c => (c.Ordinal, c.Title)).ShouldBe(
            [(0, "Front matter"), (1, "1 Survival of the sharpest"), (2, "2 Generics")]);
    }

    [Fact]
    public void Front_matter_and_part_dividers_follow_the_epub_rules()
    {
        const string markdown = """
            # Praise for this book

            Lovely.

            # Contents

            1 One

            # Part 1 Basics

            Intro to part.

            # 1 One

            Body one.

            ## 1.1 Sub

            # 2 Two

            Body two.

            # Appendix A Setup

            Install.
            """;

        var chapters = PdfChapterSplitter.Split(MarkerOutput.ReadLines(markdown));

        chapters.Select(c => (c.Ordinal, c.Title, c.SkipIndex)).ShouldBe(
            [(0, "Front matter", true), (1, "1 One", false), (2, "2 Two", false), (3, "Appendix A Setup", false)]);
        chapters[0].Markdown.ShouldContain("## Praise for this book");
        chapters[0].Markdown.ShouldContain("## Contents");
        chapters[1].Markdown.ShouldContain("## Part 1 Basics");
        chapters[1].Markdown.ShouldContain("# 1 One\n");
    }

    [Fact]
    public void Unnumbered_books_split_on_top_level_headings()
    {
        const string markdown = "# The Beginning\n\nA.\n\n## Detail\n\nB.\n\n# The End\n\nC.\n";

        var chapters = PdfChapterSplitter.Split(MarkerOutput.ReadLines(markdown));

        chapters.Select(c => (c.Ordinal, c.Title)).ShouldBe([(1, "The Beginning"), (2, "The End")]);
    }

    [Fact]
    public void Headings_inside_code_fences_are_not_chapters()
    {
        const string markdown = "# 1 One\n\n```python\n# 2 not a heading\nx = 1\n```\n\n# 2 Two\n\nB.\n";

        var chapters = PdfChapterSplitter.Split(MarkerOutput.ReadLines(markdown));

        chapters.Count.ShouldBe(2);
        chapters[0].Markdown.ShouldContain("# 2 not a heading");
    }

    [Fact]
    public void Stitches_split_headings_infers_chapter_numbers_and_ignores_back_matter_duplicates()
    {
        const string markdown = """
            # contents

            1 The rise

            # The rise of machine intelligence

            ## This chapter covers

            - things

            ## 1.1

            ## What is AI?

            Body.

            ## AI mastery:

            ## Essential techniques,

            Part 1

            ## This chapter covers

            - more

            ## 2.1

            ## Expert systems

            Body two.

            ## Summary

            - Expert systems assess data.

            ## 15 0 2 G Google it

            Garbled caption, not a chapter.

            # Appendix A Tracing the roots

            Roots.

            # References

            ## Chapter 2

            1 Shortliffe (1975).

            ## Appendix A

            2 Something.

            # Index

            AI, 1
            """;

        var chapters = PdfChapterSplitter.Split(MarkerOutput.ReadLines(markdown));

        chapters.Select(c => (c.Ordinal, c.Title, c.SkipIndex)).ShouldBe(
        [
            (0, "Front matter", true),
            (1, "1 The rise of machine intelligence", false),
            (2, "2 AI mastery: Essential techniques, Part 1", false),
            (3, "Appendix A Tracing the roots", false),
            (4, "References", true),
            (5, "Index", true),
        ]);
        chapters[1].Markdown.ShouldStartWith("# 1 The rise of machine intelligence\n");
        chapters[1].Markdown.ShouldContain("\n## 1.1 What is AI?\n");
        chapters[2].Markdown.ShouldContain("\n## 2.1 Expert systems\n");
        chapters[2].Markdown.ShouldContain("## 15 0 2 G Google it");
        chapters[2].Markdown.ShouldContain("## Summary");
        chapters[4].Markdown.ShouldContain("## Chapter 2");
        chapters[4].Markdown.ShouldContain("## Appendix A");
    }

    [Fact]
    public void Section_numbering_reveals_chapters_and_appendices_without_a_marker()
    {
        const string markdown = """
            ## 1 Understanding models

            ## 1.1 Basics

            Body.

            ## Summary

            Done.

            ## Designing software with ChatGPT 3

            ## Figure 3.1 A diagram

            ## 3.1 Getting started

            Body.

            ## Setting up ChatGPT

            Install it.

            ## A.1 Account

            Steps.

            ## Setting up GitHub Copilot B

            ## B.1 Extension

            Steps.

            ## index

            Alpha, 1
            """;

        var chapters = PdfChapterSplitter.Split(MarkerOutput.ReadLines(markdown));

        chapters.Select(c => (c.Ordinal, c.Title)).ShouldBe(
        [
            (1, "1 Understanding models"),
            (3, "3 Designing software with ChatGPT"),
            (4, "Appendix A Setting up ChatGPT"),
            (5, "Appendix B Setting up GitHub Copilot"),
            (6, "index"),
        ]);
        chapters[0].Markdown.ShouldContain("## Summary");
        chapters[1].Markdown.ShouldStartWith("# 3 Designing software with ChatGPT\n");
        chapters[1].Markdown.ShouldContain("## Figure 3.1 A diagram");
    }

    [Fact]
    public void Clean_removes_anchors_and_licence_watermarks()
    {
        var lines = MarkerOutput.Clean(MarkerOutput.ReadLines("<span id=\"page-23-0\"></span>Text\n\nLicensed to Someone <someone@example.com>\n\n<span id=\"page-2-1\"></span><span id=\"page-2-0\"></span>\n"));

        lines.Select(l => l.Text).ShouldBe(["Text", "", "", "", ""]);
    }

    [Fact]
    public void Image_links_are_rewritten_into_assets()
    {
        MarkerOutput.ImageNames("![](_page_3_Figure_1.jpeg) and ![alt](_page_4_Picture_2.png)")
            .ShouldBe(["_page_3_Figure_1.jpeg", "_page_4_Picture_2.png"], ignoreOrder: true);
        MarkerOutput.RewriteImageLinks("see ![](_page_3_Figure_1.jpeg)", "assets").ShouldBe("see ![](assets/_page_3_Figure_1.jpeg)");
    }

    [Fact]
    public void Reads_the_table_of_contents_from_meta_json()
    {
        var toc = MarkerOutput.TableOfContents(Path.Combine(Fixtures.Root, "pdf", "sample-book.marker_meta.json"));

        toc.ShouldContain("1 Feature Stores");
        toc.ShouldContain("2.2 The two-tower model");
    }

    private static IReadOnlyList<PdfChapter> Split(string markdown) => PdfChapterSplitter.Split(MarkerOutput.ReadLines(markdown));

    [Fact]
    public void A_book_without_chapter_numbers_is_cut_at_its_top_level_headings_even_with_a_contents_page()
    {
        const string markdown = "# Contents\n\nThe Fox 1\nThe Crow 9\n\n# The Fox\n\nA fox story.\n\n## A section\n\nMore.\n\n# The Crow\n\nA crow story.\n\n# Index\n\nfox, 1\n";

        var chapters = Split(markdown);

        chapters.Select(c => (c.Ordinal, c.Title, c.SkipIndex)).ShouldBe(
            [(1, "Contents", true), (2, "The Fox", false), (3, "The Crow", false), (4, "Index", true)]);
        chapters[1].Markdown.ShouldContain("## A section");
        chapters[1].Markdown.ShouldNotContain("crow story");
    }

    [Fact]
    public void A_heading_ending_in_a_colon_does_not_take_the_fence_list_table_or_picture_below_it()
    {
        const string markdown = "# 1 First\n\nText.\n\n## Example:\n\n```python\n# load the data\nx = 1\n```\n\n## Steps:\n\n- one\n- two\n\n## Table:\n\n| a | b |\n|---|---|\n\n## Figure:\n\n![](x.png)\n\n# 2 Next\n\nMore.\n";

        var chapters = Split(markdown);

        chapters.Select(c => c.Title).ShouldBe(["1 First", "2 Next"]);
        chapters[0].Markdown.ShouldContain("## Example:\n\n```python\n# load the data\nx = 1\n```\n");
        chapters[0].Markdown.ShouldContain("## Steps:\n\n- one\n");
        chapters[0].Markdown.ShouldContain("## Table:\n\n| a | b |\n");
        chapters[0].Markdown.ShouldContain("## Figure:\n\n![](x.png)\n");
    }

    [Fact]
    public void A_title_wrapped_over_two_lines_is_still_stitched()
    {
        var chapters = Split("## 1 AI mastery:\n\nEssential techniques\n\nText of the chapter.\n\n## 2 Next\n\nMore.\n");

        chapters.Select(c => c.Title).ShouldBe(["1 AI mastery: Essential techniques", "2 Next"]);
    }

    [Fact]
    public void References_closing_every_chapter_stay_inside_their_chapter()
    {
        const string markdown = "# 1 Introduction\n\nIntro.\n\n## 1.1 Scope\n\nScope.\n\n## References\n\n[1] A.\n\n# 2 Methods\n\nMethods.\n\n## 2.1 Data\n\nData.\n\n## References\n\n[2] B.\n\n# 3 Results\n\nResults.\n\n## 3.1 Numbers\n\nNumbers.\n\n## References\n\n[3] C.\n";

        var chapters = Split(markdown);

        chapters.Select(c => (c.Ordinal, c.Title, c.SkipIndex)).ShouldBe(
            [(1, "1 Introduction", false), (2, "2 Methods", false), (3, "3 Results", false), (4, "References", true)]);
        chapters[0].Markdown.ShouldContain("## References\n\n[1] A.");
        chapters[1].Markdown.ShouldContain("[2] B.");
        chapters[3].Markdown.ShouldContain("[3] C.");
    }

    [Fact]
    public void A_single_references_chapter_at_the_end_still_closes_the_book()
    {
        var chapters = Split("# 1 One\n\nText.\n\n# 2 Two\n\nText.\n\n# References\n\n# 3 A cited title\n\nCited.\n");

        chapters.Select(c => (c.Title, c.SkipIndex)).ShouldBe([("1 One", false), ("2 Two", false), ("References", true)]);
    }

    [Fact]
    public void A_chapter_title_keeps_the_hash_of_its_language_name()
    {
        var chapters = Split("# 1 Why C#\n\nText.\n\n# 2 Then F#\n\nMore.\n");

        chapters.Select(c => c.Title).ShouldBe(["1 Why C#", "2 Then F#"]);
        chapters[0].Markdown.ShouldStartWith("# 1 Why C#\n");
    }

    [Fact]
    public void A_code_block_holding_a_shorter_fence_hides_its_headings_from_the_splitter()
    {
        var chapters = Split("# 1 One\n\n````markdown\n```\n# 2 Not a chapter\n```\n````\n\n# 2 Two\n\nText.\n");

        chapters.Select(c => c.Title).ShouldBe(["1 One", "2 Two"]);
        chapters[0].Markdown.ShouldContain("# 2 Not a chapter");
    }
}
