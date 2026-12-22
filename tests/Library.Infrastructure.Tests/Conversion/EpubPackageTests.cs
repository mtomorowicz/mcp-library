using Library.Infrastructure.Conversion.Epub;

namespace Library.Infrastructure.Tests.Conversion;

public sealed class EpubPackageTests
{
    [Theory]
    [InlineData(null, null)]
    [InlineData("  ", null)]
    [InlineData("<p>Build <b>agents</b> &amp; tools.</p>\n<p>Second.</p>", "Build agents & tools. Second.")]
    [InlineData("Plain blurb", "Plain blurb")]
    public void Publisher_description_is_reduced_to_plain_text(string? raw, string? expected)
    {
        EpubPackage.StripMarkup(raw).ShouldBe(expected);
    }

    [Theory]
    [InlineData("en-US", "en")]
    [InlineData("EN", "en")]
    [InlineData("de_DE", "de")]
    [InlineData("none", "")]
    [InlineData("und", "")]
    [InlineData("unknown", "")]
    [InlineData("  ", "")]
    [InlineData(null, "")]
    public void Language_tags_reduce_to_the_primary_subtag_and_placeholders_count_as_missing(string? raw, string expected)
    {
        EpubPackage.NormaliseLanguage(raw).ShouldBe(expected);
    }

    [Fact]
    public void Reads_metadata_spine_and_navigation_of_alice()
    {
        var package = EpubPackage.Open(Fixtures.Epub("alice-in-wonderland.epub"));

        package.Metadata.Title.ShouldBe("Alice's Adventures in Wonderland");
        package.Metadata.Creators.ShouldContain(c => c.Contains("Carroll", StringComparison.Ordinal));
        package.Metadata.Language.ShouldBe("en");
        package.Spine.Count.ShouldBeGreaterThan(5);
        package.Navigation.Count.ShouldBeGreaterThan(5);
        package.Navigation.ShouldAllBe(n => package.Spine.Contains(n.Href));
        package.Navigation.ShouldContain(n => n.Title.Contains("Rabbit", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void Plans_alice_into_numbered_chapters()
    {
        var package = EpubPackage.Open(Fixtures.Epub("alice-in-wonderland.epub"));

        var plan = ChapterPlanner.Plan(package.Spine, package.Navigation);

        plan.Count(c => !c.SkipIndex && c.Ordinal >= 1 && c.Ordinal <= 12).ShouldBe(12);
    }

    [Fact]
    public void Chapters_nested_under_part_dividers_are_lifted_to_the_top_level_but_sections_under_chapters_are_not()
    {
        static NavNode Node(string title, params NavNode[] children) => new(new NavEntry(title, title.ToLowerInvariant().Replace(' ', '-') + ".xhtml", null), children);

        var tree = new[]
        {
            Node("Cover"),
            Node("Part I The basics", Node("1 First", Node("1.1 A section")), Node("2 Second")),
            Node("Part II More", Node("3 Third")),
            Node("Appendixes", Node("A Setup")),
            Node("Index"),
        };

        EpubPackage.Flatten(tree).Select(e => e.Title).ShouldBe(["Cover", "Part I The basics", "1 First", "2 Second", "Part II More", "3 Third", "Appendixes", "A Setup", "Index"]);

        var plan = ChapterPlanner.Plan(EpubPackage.Flatten(tree).Select(e => e.Href).ToList(), EpubPackage.Flatten(tree));
        plan.Where(c => !c.SkipIndex).Select(c => (c.Ordinal, c.Title)).ShouldBe([(1, "1 First"), (2, "2 Second"), (3, "3 Third"), (4, "A Setup")]);
        plan.Single(c => c.Ordinal == 1).Documents.ShouldBe(["part-i-the-basics.xhtml", "1-first.xhtml"]);
    }

    [Fact]
    public void Resolves_relative_hrefs_against_the_opf_directory()
    {
        EpubPackage.Resolve("OEBPS/", "Text/ch1.xhtml").ShouldBe("OEBPS/Text/ch1.xhtml");
        EpubPackage.Resolve("OEBPS/Text/", "../Images/a.png").ShouldBe("OEBPS/Images/a.png");
        EpubPackage.Resolve("", "ch1.xhtml").ShouldBe("ch1.xhtml");
        NavEntry.From("T", "Text/ch1.xhtml#p10", "OEBPS/").ShouldBe(new NavEntry("T", "OEBPS/Text/ch1.xhtml", "p10"));
    }

    [Fact]
    public void Chapters_nested_under_a_contents_entry_are_chapters_and_its_own_lines_are_not()
    {
        static NavNode Node(string title, string href, params NavNode[] children) => new(NavEntry.From(title, href, ""), children);
        NavNode[] nodes =
        [
            Node("Flatland", "a.html#t"),
            Node("CONTENTS:", "a.html#toc",
                Node("PART I: THIS WORLD", "a.html#toc1"),
                Node("PART II: OTHER WORLDS", "a.html#toc2"),
                Node("PART I: THIS WORLD", "a.html#p1"),
                Node("Section 1. Of the Nature", "a.html#s1")),
            Node("PART II: OTHER WORLDS", "b.html#p2", Node("Section 13. A Vision", "b.html#s13")),
            Node("Notes", "n.html", Node("Chapter 1", "n.html#c1")),
        ];

        EpubPackage.Flatten(nodes).Select(e => (e.Title, e.Fragment)).ShouldBe(
        [
            ("Flatland", "t"), ("CONTENTS:", "toc"), ("PART I: THIS WORLD", "p1"), ("Section 1. Of the Nature", "s1"),
            ("PART II: OTHER WORLDS", "p2"), ("Section 13. A Vision", "s13"), ("Notes", null),
        ]);
    }

    [Fact]
    public void A_title_broken_over_lines_is_one_line()
    {
        NavEntry.From("Chapter 1\n      The  beginning", "c1.html#x", "OEBPS/").ShouldBe(new NavEntry("Chapter 1 The beginning", "OEBPS/c1.html", "x"));
    }
}
