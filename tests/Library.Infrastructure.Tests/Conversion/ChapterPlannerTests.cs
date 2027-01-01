using Library.Infrastructure.Conversion.Epub;

namespace Library.Infrastructure.Tests.Conversion;

public sealed class ChapterPlannerTests
{
    private static NavEntry Nav(string title, string href) => NavEntry.From(title, href, "");

    [Fact]
    public void Merges_front_matter_and_keeps_the_books_chapter_numbers()
    {
        string[] spine = ["title.html", "copyright.html", "preface.html", "ch1.html", "ch1b.html", "ch2.html", "appa.html", "index.html"];
        NavEntry[] nav =
        [
            Nav("Title", "title.html"), Nav("Copyright", "copyright.html"), Nav("Preface", "preface.html"),
            Nav("1 The rise of agents", "ch1.html"), Nav("1.1 Defining agents", "ch1.html#p10"),
            Nav("2 Core components", "ch2.html"), Nav("Appendix A Setup", "appa.html"), Nav("Index", "index.html"),
        ];

        var plan = ChapterPlanner.Plan(spine, nav);

        plan.Select(c => (c.Ordinal, c.Title, c.SkipIndex)).ShouldBe(
        [
            (0, "Front matter", true),
            (1, "1 The rise of agents", false),
            (2, "2 Core components", false),
            (3, "Appendix A Setup", false),
            (4, "Index", true),
        ]);
        plan[0].Documents.ShouldBe(["title.html", "copyright.html", "preface.html"]);
        plan[1].Documents.ShouldBe(["ch1.html", "ch1b.html"]);
    }

    [Fact]
    public void Gaps_in_numbering_are_respected_but_never_go_backwards()
    {
        string[] spine = ["c1.html", "c3.html", "c2.html"];
        NavEntry[] nav = [Nav("1 One", "c1.html"), Nav("3 Three", "c3.html"), Nav("2 Two again", "c2.html")];

        var plan = ChapterPlanner.Plan(spine, nav);

        plan.Select(c => c.Ordinal).ShouldBe([1, 3, 4]);
    }

    [Fact]
    public void Books_without_numbered_chapters_are_numbered_sequentially_with_skips_flagged()
    {
        string[] spine = ["cover.html", "intro.html", "story.html", "notes.html"];
        NavEntry[] nav = [Nav("Cover", "cover.html"), Nav("Introduction", "intro.html"), Nav("The Story", "story.html"), Nav("Notes", "notes.html")];

        var plan = ChapterPlanner.Plan(spine, nav);

        plan.Select(c => (c.Ordinal, c.Title, c.SkipIndex)).ShouldBe(
            [(1, "Cover", true), (2, "Introduction", false), (3, "The Story", false), (4, "Notes", true)]);
    }

    [Theory]
    [InlineData("3 Title", 3)]
    [InlineData("Chapter 12: Things", 12)]
    [InlineData("CHAPTER IV. Down the hole", 4)]
    [InlineData("7. Dotted", 7)]
    [InlineData("Appendix A", null)]
    [InlineData("Introduction", null)]
    [InlineData("I think therefore", null)]
    [InlineData("C. Practical issues", null)]
    [InlineData("D. Proofs", null)]
    [InlineData("Chapter L", 50)]
    [InlineData("XII. Twelve", 12)]
    public void Parses_leading_chapter_numbers(string title, int? expected)
    {
        ChapterPlanner.ChapterNumber(title).ShouldBe(expected);
    }

    [Fact]
    public void Part_dividers_open_the_following_chapter_instead_of_taking_a_number()
    {
        string[] spine = ["pref.html", "ch1.html", "part2.html", "ch2.html", "apps.html", "appa.html"];
        NavEntry[] nav =
        [
            Nav("Preface", "pref.html"), Nav("1 One", "ch1.html"), Nav("Part 2 The input", "part2.html"),
            Nav("2 Two", "ch2.html"), Nav("Appendixes", "apps.html"), Nav("Appendix A Setup", "appa.html"),
        ];

        var plan = ChapterPlanner.Plan(spine, nav);

        plan.Select(c => (c.Ordinal, c.Title)).ShouldBe([(0, "Front matter"), (1, "1 One"), (2, "2 Two"), (3, "Appendix A Setup")]);
        plan[2].Documents.ShouldBe(["part2.html", "ch2.html"]);
        plan[3].Documents.ShouldBe(["apps.html", "appa.html"]);
    }

    [Theory]
    [InlineData("About the Authors", true)]
    [InlineData("ABOUT THE AUTHOR", true)]
    [InlineData("End User License Agreement", true)]
    [InlineData("Connect with Dummies", true)]
    [InlineData("Cover", true)]
    [InlineData("Index", true)]
    [InlineData("appendix A Trying out LangChain", false)]
    [InlineData("Covering the basics", false)]
    [InlineData("12 Indexing strategies", false)]
    [InlineData("THE FULL PROJECT GUTENBERG™ LICENSE", true)]
    [InlineData("Project Gutenberg License", true)]
    [InlineData("Projects worth building", false)]
    [InlineData("References", true)]
    [InlineData("References and Further Reading", true)]
    [InlineData("Notes and References", true)]
    [InlineData("Bibliography, Notes & Index", true)]
    [InlineData("Selected Bibliography", true)]
    [InlineData("Index of Terms", true)]
    [InlineData("Glossary of Key Terms", true)]
    [InlineData("Copyright © 2024 by the author", true)]
    [InlineData("Copyright and Credits", true)]
    [InlineData("Title Page", true)]
    [InlineData("Contents in Detail", true)]
    [InlineData("Acknowledgements", true)]
    [InlineData("Index.", true)]
    [InlineData("References and Borrowing", false)]
    [InlineData("Index Funds", false)]
    [InlineData("Indexes and Query Plans", false)]
    [InlineData("Notes on the Synthesis of Form", false)]
    [InlineData("Cover Letters That Work", false)]
    [InlineData("Contents of a Good Commit Message", false)]
    [InlineData("Copyright and Open Source Licences", false)]
    [InlineData("Acknowledging Uncertainty", false)]
    [InlineData("Glossary Driven Design", false)]
    [InlineData("Dedication to the Craft", false)]
    [InlineData("Further Reading", false)]
    [InlineData("Contents in Brief", true)]
    [InlineData("Index of Names and Subjects", true)]
    [InlineData("Index of First Lines", true)]
    [InlineData("Index to Volume 1", true)]
    [InlineData("Notes, References, and Index", true)]
    [InlineData("Notes and Sources", true)]
    [InlineData("Notes & Sources", true)]
    [InlineData("Notes to Chapter 3", true)]
    [InlineData("Notes to the Chapters", true)]
    [InlineData("Bibliography and Further Reading", true)]
    [InlineData("References and Suggested Reading", true)]
    [InlineData("References/Bibliography", true)]
    [InlineData("Index*", true)]
    [InlineData("Notes†", true)]
    [InlineData("Index 512", true)]
    [InlineData("Glossary of Symbols", true)]
    [InlineData("Copyright and Permissions", true)]
    [InlineData("Copyright, 2020", true)]
    [InlineData("Acknowledgments for the Second Edition", true)]
    [InlineData("Index of Economic Freedom", false)]
    [InlineData("Notes on the Text", false)]
    [InlineData("Notes to Myself", false)]
    [InlineData("Sources of Power", false)]
    [InlineData("References 2.0", false)]
    [InlineData("Permissions", false)]
    [InlineData("Glossary of Failure", false)]
    public void Recognises_front_and_back_matter_to_skip(string title, bool expected)
    {
        ChapterPlanner.IsSkippable(title).ShouldBe(expected);
    }

    [Theory]
    [InlineData("Part 2 Summarization", true)]
    [InlineData("PART III", true)]
    [InlineData("Part One: Foundations", true)]
    [InlineData("Appendixes", true)]
    [InlineData("Appendix A Setup", false)]
    [InlineData("Partial derivatives", false)]
    [InlineData("3 Parts of a system", false)]
    public void Recognises_part_dividers(string title, bool expected)
    {
        ChapterPlanner.IsDivider(title).ShouldBe(expected);
    }

    [Fact]
    public void Single_document_books_become_one_chapter()
    {
        var plan = ChapterPlanner.Plan(["book.html"], []);

        plan.Count.ShouldBe(1);
        plan[0].Ordinal.ShouldBe(1);
        plan[0].Documents.ShouldBe(["book.html"]);
    }

    [Fact]
    public void A_book_whose_table_of_contents_names_nothing_is_one_indexed_chapter_under_its_own_title()
    {
        var plan = ChapterPlanner.Plan(["a.xhtml", "b.xhtml", "c.xhtml"], [], "Collected Essays");

        plan.ShouldHaveSingleItem().ShouldSatisfyAllConditions(
            c => c.Title.ShouldBe("Collected Essays"),
            c => c.SkipIndex.ShouldBeFalse(),
            c => c.Documents.ShouldBe(["a.xhtml", "b.xhtml", "c.xhtml"]));
        ChapterPlanner.Plan(["a.xhtml"], [Nav("Cover", "a.xhtml")], "Collected Essays").Single().ShouldSatisfyAllConditions(
            c => c.Title.ShouldBe("Collected Essays"),
            c => c.SkipIndex.ShouldBeFalse());
        ChapterPlanner.Plan(["a.xhtml"], []).Single().SkipIndex.ShouldBeFalse();
    }

    [Fact]
    public void A_part_entry_that_shares_its_file_with_the_first_chapter_does_not_swallow_it()
    {
        string[] spine = ["ch01.xhtml", "ch02.xhtml", "ch03.xhtml"];
        NavEntry[] nav = [Nav("Part I Basics", "ch01.xhtml"), Nav("1 First", "ch01.xhtml#c1"), Nav("2 Second", "ch02.xhtml"), Nav("3 Third", "ch03.xhtml")];

        var plan = ChapterPlanner.Plan(spine, nav);

        plan.Select(c => (c.Ordinal, c.Title, c.Documents.Single())).ShouldBe(
            [(1, "1 First", "ch01.xhtml"), (2, "2 Second", "ch02.xhtml"), (3, "3 Third", "ch03.xhtml")]);
    }

    [Fact]
    public void Parts_with_no_chapters_between_them_are_the_chapters()
    {
        string[] spine = ["intro.html", "p1.html", "p2.html", "p3.html", "notes.html"];
        NavEntry[] nav = [Nav("Introduction", "intro.html"), Nav("Part 1 Seeing", "p1.html"), Nav("Part 2 Doing", "p2.html"), Nav("Part III: Being", "p3.html"), Nav("Notes", "notes.html")];

        var plan = ChapterPlanner.Plan(spine, nav);

        plan.Select(c => (c.Ordinal, c.Title, c.SkipIndex)).ShouldBe(
            [(0, "Front matter", true), (1, "Part 1 Seeing", false), (2, "Part 2 Doing", false), (3, "Part III: Being", false), (4, "Notes", true)]);
    }

    [Fact]
    public void Numbered_sections_are_chapters_and_a_part_with_its_epigraph_opens_the_next_one()
    {
        string[] spine = ["title.html", "p1.html", "q1.html", "s1.html", "s2.html", "p2.html", "q2.html", "s3.html", "licence.html"];
        NavEntry[] nav =
        [
            Nav("A Romance", "title.html"), Nav("PART I: THIS WORLD", "p1.html"), Nav("\"Be patient, for the world is broad and wide.\"", "q1.html"),
            Nav("Section 1. Of the Nature", "s1.html"), Nav("Section 2. Of the Climate", "s2.html"),
            Nav("PART II: OTHER WORLDS", "p2.html"), Nav("\u201CO brave new worlds\u201D", "q2.html"), Nav("Section 3. A Vision", "s3.html"),
            Nav("THE FULL PROJECT GUTENBERG\u2122 LICENSE", "licence.html"),
        ];

        var plan = ChapterPlanner.Plan(spine, nav);

        plan.Select(c => (c.Ordinal, c.Title, c.SkipIndex)).ShouldBe(
        [
            (0, "Front matter", true),
            (1, "Section 1. Of the Nature", false),
            (2, "Section 2. Of the Climate", false),
            (3, "Section 3. A Vision", false),
            (4, "THE FULL PROJECT GUTENBERG\u2122 LICENSE", true),
        ]);
        plan[0].Documents.ShouldBe(["title.html"]);
        plan[1].Documents.ShouldBe(["p1.html", "q1.html", "s1.html"]);
        plan[3].Documents.ShouldBe(["p2.html", "q2.html", "s3.html"]);
    }

    [Fact]
    public void A_chapter_whose_title_is_a_quotation_stays_a_chapter_unless_a_part_opens_just_before_it()
    {
        string[] spine = ["c1.html", "c2.html", "c3.html"];
        NavEntry[] nav = [Nav("1 Start", "c1.html"), Nav("\"Hello, world\" in practice", "c2.html"), Nav("3 End", "c3.html")];

        ChapterPlanner.Plan(spine, nav).Select(c => c.Title).ShouldBe(["1 Start", "\"Hello, world\" in practice", "3 End"]);
    }
}
