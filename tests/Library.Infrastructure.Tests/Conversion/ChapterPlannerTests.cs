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
}
