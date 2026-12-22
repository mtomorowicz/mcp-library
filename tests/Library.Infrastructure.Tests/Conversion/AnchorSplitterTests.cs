using Library.Infrastructure.Conversion.Epub;

namespace Library.Infrastructure.Tests.Conversion;

public sealed class AnchorSplitterTests
{
    private const string TwoChapters = """
        <html><head><title>t</title></head><body class="x">
        <div class="chapter"><h2><a id="c1"></a>Chapter I</h2>
        <p>First text.</p></div>
        <div class="chapter"><h2><a id="c2"></a>Chapter II</h2>
        <p>Second text.</p></div>
        <section><h2 id="licence">Licence</h2><p>Terms.</p></section>
        </body></html>
        """;

    private static NavEntry Nav(string title, string href) => NavEntry.From(title, href, "");

    [Fact]
    public void Cuts_before_the_wrapper_of_the_heading_that_holds_the_anchor()
    {
        var pieces = AnchorSplitter.Split(TwoChapters, ["c2", "licence"]);

        pieces.Select(p => p.Fragments).ShouldBe([[], ["c2"], ["licence"]]);
        pieces[0].Html.ShouldContain("First text.");
        pieces[0].Html.ShouldNotContain("Chapter II");
        pieces[1].Html.ShouldContain("<div class=\"chapter\"><h2><a id=\"c2\"></a>Chapter II</h2>");
        pieces[1].Html.ShouldNotContain("Licence");
        pieces[2].Html.ShouldContain("<section><h2 id=\"licence\">Licence</h2><p>Terms.</p></section>");
        pieces.ShouldAllBe(p => p.Html.StartsWith("<html><head><title>t</title></head><body class=\"x\">") && p.Html.TrimEnd().EndsWith("</body></html>"));
    }

    [Fact]
    public void An_anchor_that_is_missing_or_has_no_text_before_it_starts_nothing()
    {
        AnchorSplitter.Split(TwoChapters, ["nowhere"]).ShouldHaveSingleItem().Html.ShouldBe(TwoChapters);

        var pieces = AnchorSplitter.Split("<body><div><h1 id=\"top\">Title</h1><h2 id=\"sub\">Sub</h2><p>Text</p></div></body>", ["top", "sub"]);
        pieces.Select(p => p.Fragments).ShouldBe([["top"], ["sub"]]);
        pieces[0].Html.ShouldBe("<body><div><h1 id=\"top\">Title</h1></body>");
    }

    [Fact]
    public void Later_entries_into_a_document_become_documents_of_their_own()
    {
        string[] spine = ["cover.html", "book.html", "end.html"];
        NavEntry[] nav =
        [
            Nav("Cover", "cover.html"), Nav("Chapter I", "book.html#c1"), Nav("Chapter II", "book.html#c2"),
            Nav("Licence", "book.html#licence"), Nav("End", "end.html"),
        ];

        var split = AnchorSplitter.Apply(spine, nav, d => d == "book.html" ? TwoChapters : "<body><p>x</p></body>");

        split.Spine.ShouldBe(["cover.html", "book.html", "book.part1.html", "book.part2.html", "end.html"]);
        split.Navigation.Select(e => e.Href).ShouldBe(["cover.html", "book.html", "book.part1.html", "book.part2.html", "end.html"]);
        split.Documents.Keys.ShouldBe(["book.html", "book.part1.html", "book.part2.html"], ignoreOrder: true);
        split.Documents["book.part1.html"].ShouldContain("Second text.");

        var plan = ChapterPlanner.Plan(split.Spine, split.Navigation);
        plan.Select(c => (c.Title, c.Documents.Single())).ShouldBe(
            [("Front matter", "cover.html"), ("Chapter I", "book.html"), ("Chapter II", "book.part1.html"), ("Licence", "book.part2.html"), ("End", "end.html")]);
    }

    [Fact]
    public void A_book_with_one_entry_per_document_and_numbered_sections_is_left_alone()
    {
        string[] spine = ["ch1.html", "ch2.html"];
        NavEntry[] nav = [Nav("1 One", "ch1.html#title"), Nav("1.1 Lists", "ch1.html#c2"), Nav("2 Two", "ch2.html")];
        var read = 0;

        var split = AnchorSplitter.Apply(spine, nav, _ =>
        {
            read++;
            return TwoChapters;
        });

        split.Spine.ShouldBe(spine);
        split.Navigation.ShouldBe(nav);
        split.Documents.ShouldBeEmpty();
        read.ShouldBe(0);
    }

    [Fact]
    public void A_piece_never_takes_the_name_of_a_document_the_book_already_has()
    {
        string[] spine = ["book.html", "book.part1.html"];
        NavEntry[] nav = [Nav("Chapter I", "book.html#c1"), Nav("Chapter II", "book.html#c2"), Nav("Other", "book.part1.html")];

        var split = AnchorSplitter.Apply(spine, nav, _ => TwoChapters);

        split.Spine.ShouldBe(["book.html", "book_.part1.html", "book.part1.html"]);
    }
}
