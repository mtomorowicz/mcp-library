using Library.Infrastructure.Conversion.Epub;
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
    public void A_chapter_headed_by_its_number_alone_keeps_that_as_its_title()
    {
        var chapters = Split("# Chapter 1\n\nIt began in winter.\n\n# Chapter 2\n\nIt went on in spring.\n\n# Chapter 3\n\nIt ended in autumn.\n\n# Appendix A\n\nA table of dates.\n");

        chapters.Select(c => (c.Ordinal, c.Title)).ShouldBe([(1, "Chapter 1"), (2, "Chapter 2"), (3, "Chapter 3"), (4, "Appendix A")]);
    }

    [Fact]
    public void A_section_named_like_front_matter_does_not_cut_the_chapter()
    {
        var chapters = Split("# 1 Income Tax\n\n## 1.1 Rates\n\nWhat is owed.\n\n## Credits\n\nWhat comes off it.\n\n## 1.2 Deductions\n\nWhat is not counted.\n\n# 2 Sales Tax\n\n## 2.1 Rates\n\nWhat is added.\n");

        chapters.Select(c => (c.Ordinal, c.Title)).ShouldBe([(1, "1 Income Tax"), (2, "2 Sales Tax")]);
        chapters[0].Markdown.ShouldContain("What comes off it.");
    }

    [Theory]
    [InlineData("Notes and Sources")]
    [InlineData("Index of Names and Subjects")]
    [InlineData("Bibliography and Further Reading")]
    [InlineData("Notes to the Chapters")]
    public void Back_matter_with_a_longer_title_still_closes_the_book(string title)
    {
        var chapters = Split($"# 1 One\n\n## 1.1 A\n\nText one.\n\n# 2 Two\n\n## 2.1 B\n\nText two.\n\n# {title}\n\nChapter 3\n\n## Chapter 3\n\nsmith, 12\n\n## Chapter 4\n\njones, 40\n");

        chapters.Select(c => (c.Ordinal, c.Title, c.SkipIndex)).ShouldBe([(1, "1 One", false), (2, "2 Two", false), (3, title, true)]);
    }

    [Fact]
    public void A_chapter_numeral_that_was_read_into_the_heading_is_put_back_by_the_chapter_s_place()
    {
        // The numeral glued to the first word, once more on the second line, without its tens digit, and with its digits apart.
        string[] headings = [
            "1Setting out", "2A map and a compass", "3 Reading 3 the ground", "4 Weather", "5Finding water", "6 Fire", "7 Shelter", "8 Knots", "9 Signals",
            "0Crossing rivers", "1Night 1 marches", "2A word 1 on boots", "3 Food for 1 the road", "1 4Going home",
        ];
        // As in the book this comes from: the sections are numbered, which is how a chapter without a readable number gets one.
        var markdown = string.Concat(headings.Select((h, i) =>
            $"## {h}\n\n## This chapter covers\n\n- one thing\n\nThe text of chapter {i + 1}. {string.Join(' ', Enumerable.Repeat("A walker learns this on the first day out.", 6))}\n\n## {i + 1}.1 A section\n\nMore of it.\n\n## {i + 1}.2 Another\n\nAnd more.\n\n"));

        var chapters = Split(markdown);

        chapters.Select(c => (c.Ordinal, c.Title)).ShouldBe([
            (1, "1 Setting out"), (2, "2 A map and a compass"), (3, "3 Reading the ground"), (4, "4 Weather"), (5, "5 Finding water"), (6, "6 Fire"), (7, "7 Shelter"),
            (8, "8 Knots"), (9, "9 Signals"), (10, "10 Crossing rivers"), (11, "11 Night marches"), (12, "12 A word on boots"), (13, "13 Food for the road"), (14, "14 Going home"),
        ]);
        chapters[9].Markdown.ShouldContain("The text of chapter 10.");
    }

    [Theory]
    // One title that begins with a digit and a capital is a title: the damage is the style of a whole book.
    [InlineData("Plain geometry|Curves|3D Graphics|Light", "Plain geometry|Curves|3D Graphics|Light")]
    [InlineData("1Setting out|2 Maps|3D Graphics|4 Light", "1Setting out|2 Maps|3D Graphics|4 Light")]
    // A book that numbers its chapters anew in every part: "1 Again" in eleventh place has lost nothing.
    [InlineData("1 A|2 B|3 C|4 D|5 E|6 F|7 G|8 H|9 I|10 J|1 Again|2 Once more|3 And again", "1 A|2 B|3 C|4 D|5 E|6 F|7 G|8 H|9 I|10 J|1 Again|2 Once more|3 And again")]
    // A number inside the title that is not the chapter's own stays.
    [InlineData("1Setting out|2The 7 seas|3Top 10 knots|4 Weather", "1 Setting out|2 The 7 seas|3 Top 10 knots|4 Weather")]
    public void Titles_that_only_look_damaged_are_left_as_they_are(string before, string after)
    {
        var restored = PdfChapterSplitter.RestoreNumerals(before.Split('|').Select(t => (t, ChapterPlanner.ChapterNumber(t))).ToList(), 1);

        restored.Select(r => r.Title).ShouldBe(after.Split('|'));
    }

    [Fact]
    public void A_heading_that_only_begins_like_back_matter_does_not_end_the_book()
    {
        const string markdown = "# 1 Saving\n\nText.\n\n## 1.1 Why\n\nText.\n\n# Index Funds\n\nWhat an index fund is.\n\n# 2 Investing\n\nText.\n\n## 2.1 How\n\nText.\n\n"
            + "# References and Borrowing\n\nBorrowed.\n\n# 3 Lifetimes\n\nText.\n\n## 3.1 Scope\n\nText.\n\n# Index\n\nfund, 3\n";

        var chapters = Split(markdown);

        chapters.Select(c => (c.Title, c.SkipIndex)).ShouldBe([("1 Saving", false), ("2 Investing", false), ("3 Lifetimes", false), ("Index", true)]);
        chapters[0].Markdown.ShouldContain("What an index fund is.");
        chapters[1].Markdown.ShouldContain("Borrowed.");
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

    [Fact]
    public void A_chapter_number_set_above_its_title_is_one_chapter_heading()
    {
        const string markdown = """
            ## Contents

            Some Maths 1

            ## Chapter 1

            ## A Little Simple Maths

            ## 1.1 Propositional Logic

            Logic it is.

            ## 2

            ## Specifying a Clock

            A clock, then.

            ## 2.1 Behaviours

            More of it.
            """;

        var chapters = Split(markdown);

        chapters.Select(c => (c.Ordinal, c.Title)).ShouldBe([(0, "Front matter"), (1, "Chapter 1 A Little Simple Maths"), (2, "2 Specifying a Clock")]);
        chapters[1].Markdown.ShouldStartWith("# Chapter 1 A Little Simple Maths\n\n## 1.1 Propositional Logic");
        chapters[2].Markdown.ShouldNotContain("## Specifying a Clock");
    }

    [Fact]
    public void Numbers_and_titles_listed_in_turn_are_a_table_of_contents_not_chapters()
    {
        const string markdown = """
            ## Contents

            ## 1

            ## A Little Simple Maths

            ## 2

            ## Specifying a Clock

            ## 1 A Little Simple Maths

            Logic it is.

            ## 2 Specifying a Clock

            A clock, then.
            """;

        var chapters = Split(markdown);

        chapters.Select(c => (c.Ordinal, c.Title)).ShouldBe([(0, "Front matter"), (1, "1 A Little Simple Maths"), (2, "2 Specifying a Clock")]);
        chapters[1].Markdown.ShouldContain("Logic it is.");
    }

    [Fact]
    public void Appendices_named_by_a_letter_under_an_appendix_heading_are_chapters_even_after_the_references()
    {
        const string markdown = """
            ## 1 Introduction

            Text of the first.

            ## 2 The Language

            Text of the second.

            ## References

            [1] A paper.

            ## Appendix

            ## A The Grammar

            The grammar in full.

            ## B The Translation

            ## B.1 An Algorithm

            Its translation.

            ## C Translator Options

            Every option.

            ## Index

            ## assert statement, 25
            """;

        var chapters = Split(markdown);

        chapters.Select(c => (c.Ordinal, c.Title, c.SkipIndex)).ShouldBe(
        [
            (1, "1 Introduction", false), (2, "2 The Language", false), (3, "References", true),
            (4, "Appendix A The Grammar", false), (5, "Appendix B The Translation", false), (6, "Appendix C Translator Options", false),
            (7, "Index", true),
        ]);
        chapters[3].Markdown.ShouldContain("The grammar in full.");
        chapters[5].Markdown.ShouldContain("Every option.");
        chapters[6].Markdown.ShouldContain("assert statement, 25");
    }

    [Fact]
    public void A_heading_that_starts_with_a_letter_is_an_appendix_only_under_an_appendix_heading()
    {
        var chapters = Split("## 1 Basics\n\nText.\n\n## A Closer Look\n\nStill the first chapter.\n\n## 2 More\n\nText.\n");

        chapters.Select(c => c.Title).ShouldBe(["1 Basics", "2 More"]);
        chapters[0].Markdown.ShouldContain("## A Closer Look");
    }

    [Fact]
    public void A_line_of_a_specification_marker_took_for_a_heading_is_text_again()
    {
        const string markdown = """
            ## 1 A Clock

            It starts with

            ## module HourClock

            and then defines

            ## HCini ∆= hr ∈ (1 . . 12)

            ## (8.8) ✷✸(¬enabled hAiv ) ∨ ✷✸hAiv

            ## INIT Init

            ## 1.1 The Next Step:

            HCnxt == hr' = hr + 1

            ## NEXT STEPS

            Done.
            """;

        var chapter = PdfChapterSplitter.Split(MarkerOutput.Clean(MarkerOutput.ReadLines(markdown))).Single();

        chapter.Markdown.Split('\n').Where(l => l.StartsWith('#')).ShouldBe(["# 1 A Clock", "## 1.1 The Next Step:", "## NEXT STEPS"]);
        chapter.Markdown.ShouldContain("\nmodule HourClock\n");
        chapter.Markdown.ShouldContain("\nHCini ≜ hr ∈ (1 . . 12)\n");
        chapter.Markdown.ShouldContain("\n(8.8) □◇(¬enabled hAiv ) ∨ □◇hAiv\n");
        chapter.Markdown.ShouldContain("\nINIT Init\n");
    }

    [Fact]
    public void A_contents_list_of_numbers_and_titles_directly_in_front_of_the_first_chapter_does_not_take_it()
    {
        const string markdown = """
            ## Contents

            ## 1

            ## A Little Simple Maths

            ## 2

            ## Specifying a Clock

            ## 1

            ## A Little Simple Maths

            Logic it is.

            ## 1.1 Propositional Logic

            More logic.

            ## 2

            ## Specifying a Clock

            A clock, then.
            """;

        var chapters = Split(markdown);

        chapters.Select(c => (c.Ordinal, c.Title)).ShouldBe([(0, "Front matter"), (1, "1 A Little Simple Maths"), (2, "2 Specifying a Clock")]);
        chapters[1].Markdown.ShouldContain("Logic it is.");
        chapters[0].Markdown.ShouldNotContain("Logic it is.");
    }

    [Theory]
    [InlineData("## 1 Basics\n\nText.\n\n## Appendices\n\n## Appendix A Installation\n\nText.\n\n## A Note on Versions\n\nText.\n\n## Appendix B Tools\n\nText.\n\n## B Trees Revisited\n\nText.\n",
        "1 Basics|Appendix A Installation|Appendix B Tools")]
    [InlineData("## Contents\n\n## Preface\n\nText.\n\n## Appendix\n\n## 1 Basics\n\nText.\n\n## A Brief History\n\nText.\n\n## 2 More\n\nText.\n", "Front matter|1 Basics|2 More")]
    [InlineData("## 1 Basics\n\nText.\n\n## Appendix\n\n## Installing the Tools\n\nText.\n\n## A Word on Licences\n\nText.\n", "1 Basics|Appendix")]
    public void A_heading_that_starts_with_the_article_is_not_a_lettered_appendix(string markdown, string titles)
    {
        Split(markdown).Select(c => c.Title).ShouldBe(titles.Split('|'));
    }

    [Theory]
    [InlineData("1.1 The == and != Operators")]
    [InlineData("Choosing Between == and is")]
    [InlineData("Short Variable Declarations with :=")]
    [InlineData("Sending with <- on a Channel")]
    [InlineData("Setting DEBUG = True")]
    [InlineData("The □ Operator")]
    [InlineData("The ≜ Symbol")]
    [InlineData("1.1 Why x ∈ S Matters")]
    [InlineData("2 Assignment: x = y")]
    [InlineData("local variables")]
    [InlineData("instance methods")]
    [InlineData("module system")]
    [InlineData("constant expressions")]
    [InlineData("Extract → Transform → Load")]
    [InlineData("NEXT STEPS")]
    [InlineData("Always (□) and Eventually (◇)")]
    [InlineData("The ∧ and ∨ Operators")]
    [InlineData("Quantifiers: ∀ and ∃")]
    [InlineData("Sets: ∈ and ∉")]
    [InlineData("The /\\ and \\/ of TLA+")]
    [InlineData("REST = Representational State Transfer")]
    [InlineData("C++ = C with Classes")]
    [InlineData("Key-Value = Map")]
    [InlineData("No = Yes")]
    [InlineData("Go := Short Declarations")]
    [InlineData("□ Checklist for Reviews")]
    [InlineData("Why semicolons matter;")]
    [InlineData("variables in scope")]
    [InlineData("constants of nature")]
    [InlineData("assume no failures")]
    [InlineData("theorem of Pythagoras")]
    [InlineData("¬ Negation")]
    [InlineData("Logic: ∧, ∨, ¬, ⇒")]
    [InlineData("Operators ∧ ∨ ¬ ⇒ ≡")]
    public void A_title_that_mentions_an_operator_stays_a_heading(string title)
    {
        var chapter = PdfChapterSplitter.Split(MarkerOutput.Clean(MarkerOutput.ReadLines($"## 1 First\n\nText.\n\n## {title}\n\nMore.\n\n## 3 Last\n\nEnd.\n")));

        chapter.SelectMany(c => c.Markdown.Split('\n')).ShouldContain(line => line.StartsWith('#') && line.EndsWith(title, StringComparison.Ordinal));
        chapter.Select(c => c.Ordinal).ShouldBe(title.StartsWith('2') ? [1, 2, 3] : [1, 3]);
    }

    [Theory]
    [InlineData("module HourClock")]
    [InlineData("extends Naturals, Sequences")]
    [InlineData("variable hr")]
    [InlineData("local instance Naturals")]
    [InlineData("HCini ≜ hr ∈ (1 . . 12)")]
    [InlineData("Mutex ≜")]
    [InlineData("OneOf (s) ≜ {s[i] : i ∈ domain s}")]
    [InlineData("TypeInvariant = The type-correctness invariant.")]
    [InlineData("x[i] := 1 || x[j] := 2")]
    [InlineData("G.def ::= ident tok(“==”) G.expr")]
    [InlineData("WFvars ((QCond ∧ MemQWr ) ∨ MemQRd)")]
    [InlineData("∧ x 0 ∈ 1 . . Len(y)")]
    [InlineData("(8.8) □◇(¬enabled hAiv ) ∨ □◇hAiv")]
    [InlineData("INIT Init")]
    [InlineData("int x = 10;")]
    [InlineData("Init == x = 0")]
    [InlineData("Next == x' = x + 1")]
    [InlineData("Spec == Init /\\ [][Next]_vars")]
    [InlineData("/\\ x' = x + 1")]
    [InlineData("UNCHANGED <<x, y>>")]
    [InlineData("ok = TRUE")]
    [InlineData("goto l1;")]
    [InlineData("end while;")]
    [InlineData("await ready;")]
    [InlineData("∧ let n ≜ Len(q) in q′ = Tail(q)")]
    [InlineData("in ∧ x′ = x + 1 ∧ y′ = y")]
    public void A_line_with_the_shape_of_a_definition_or_a_formula_is_not_a_heading(string line)
    {
        var chapter = PdfChapterSplitter.Split(MarkerOutput.Clean(MarkerOutput.ReadLines($"## 1 First\n\nText.\n\n## {line}\n\nMore.\n"))).Single();

        chapter.Markdown.ShouldContain("\n" + line + "\n");
        chapter.Markdown.Split('\n').Count(l => l.StartsWith('#')).ShouldBe(1);
    }

    [Theory]
    [InlineData("HCnxt ∆= hr 0 = if hr 6= 12 then hr + 1 else 1", "HCnxt ≜ hr 0 = if hr ≠ 12 then hr + 1 else 1")]
    [InlineData("NoVal ∆= choose v : v ∈/ Val", "NoVal ≜ choose v : v ∉ Val")]
    [InlineData("[i ∈ 1.. N 7→ FALSE]", "[i ∈ 1.. N ↦ FALSE]")]
    [InlineData("x6=y and 16= 2 and a 7→b", "x6=y and 16= 2 and a 7→b")]
    [InlineData("HC ∆= HCini ∧ ✷[HCnxt]hr and ✷✸hAiv", "HC ≜ HCini ∧ □[HCnxt]hr and □◇hAiv")]
    [InlineData("The rating was ✷ ✷ ✷ and ✸✸", "The rating was ✷ ✷ ✷ and ✸✸")]
    [InlineData(@"the actual  $\mathrm { T L A ^ { + } }$  specification", @"the actual  $\mathrm { TLA ^ { + } }$  specification")]
    [InlineData(@"such as  $[ h r = 1 ] \rightarrow [ h r = 1 2 ]$ , is a step", @"such as  $[ hr = 1 ] \rightarrow [ hr = 12 ]$ , is a step")]
    [InlineData("it costs $5 a b or $6 here", "it costs $5 a b or $6 here")]
    [InlineData("If you buy 3 at $5 each, 3 x 5 = $15 in total.", "If you buy 3 at $5 each, 3 x 5 = $15 in total.")]
    [InlineData(@"a price of \$5 = x and \$6", @"a price of \$5 = x and \$6")]
    [InlineData("Set `$a = 1 2 3` and then `$b = 4 5`.", "Set `$a = 1 2 3` and then `$b = 4 5`.")]
    [InlineData("Run `kill -9 $$` to stop the shell; it costs $$$ a lot.", "Run `kill -9 $$` to stop the shell; it costs $$$ a lot.")]
    public void Clean_puts_back_what_typesetting_took_out_of_a_formula(string line, string expected) =>
        MarkerOutput.Clean([new PagedLine(line, 1)]).Single().Text.ShouldBe(expected);

    [Fact]
    public void Clean_gives_a_displayed_formula_its_delimiters_on_lines_of_their_own_and_leaves_code_alone()
    {
        var lines = MarkerOutput.ReadLines(
            "$$( x \\in S ) \\equiv\n( h r = 1 2 )$$\n\nafter a b c\n\n$$\\forall x \\quad \\text { m e a n s } \\quad y$$\n\n```\nx 6= y a b\n$$ a b $$\n```\n");

        var text = string.Join('\n', MarkerOutput.Clean(lines).Select(l => l.Text));

        text.ShouldBe("$$\n( x \\in S ) \\equiv\n( hr = 12 )\n$$\n\nafter a b c\n\n$$\n\\forall x \\quad \\text { means } \\quad y\n$$\n\n```\nx 6= y a b\n$$ a b $$\n```\n");
    }

    [Fact]
    public void A_displayed_formula_of_any_length_is_rewritten_and_one_in_a_list_item_keeps_its_indent()
    {
        var rows = Enumerable.Range(1, 70).Select(i => $"x_{{{i}}} &= a b + {i} \\\\").ToList();
        var lines = MarkerOutput.ReadLines("$$\\begin{aligned}\n" + string.Join('\n', rows) + "\n\\end{aligned}$$\n\n1. Item one\n   $$q = r$$\n2. two\n\n$$x = 1\n$$\n");

        var text = MarkerOutput.Clean(lines).Select(l => l.Text).ToList();

        text.Take(3).ShouldBe(["$$", "\\begin{aligned}", "x_{1} &= ab + 1 \\\\"]);
        text.Skip(71).Take(3).ShouldBe(["x_{70} &= ab + 70 \\\\", "\\end{aligned}", "$$"]);
        text.Skip(75).ShouldBe(["1. Item one", "   $$", "   q = r", "   $$", "2. two", "", "$$", "x = 1", "$$", ""]);
    }

    [Fact]
    public void Two_dollar_signs_that_open_no_formula_change_nothing_after_them()
    {
        var shell = MarkerOutput.ReadLines("$$ is the PID\n```sh\necho $$\n```\n");
        MarkerOutput.Clean(shell).Select(l => l.Text).ShouldBe(shell.Select(l => l.Text));

        var lines = MarkerOutput.ReadLines("Run `kill -9 $$` to stop the shell itself.\n\n$$$ is what it costs\nThe nodes A B C D form a ring and the bits 1 0 1 1 are sent.\n\nPlan B 2 is the x y plane.\n");

        MarkerOutput.Clean(lines).Select(l => l.Text).ShouldBe(lines.Select(l => l.Text));
    }
}
