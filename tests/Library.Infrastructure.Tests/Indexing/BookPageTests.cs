using Library.Core.Model;
using Library.Infrastructure.Indexing;

namespace Library.Infrastructure.Tests.Indexing;

public sealed class BookPageTests
{
    private const string Shelf =
        "# Library\n\n<!-- generated 2026-12-01 10:00 UTC by library-ingest generate-index; 2 books -->\n\n" +
        "One line per book: slug [tags] — summary.\n\n" +
        "- alpha [agents] — What alpha teaches.\n" +
        "- beta — Beta: A Book — Someone (2020)\n";

    [Fact]
    public void A_shelf_that_matches_the_database_is_returned_as_it_is()
    {
        BookPage.ReconcileShelf(Shelf, [Book("alpha"), Book("beta")]).ShouldBeSameAs(Shelf);
    }

    [Fact]
    public void A_book_indexed_after_the_file_was_written_is_added_and_counted()
    {
        var shelf = BookPage.ReconcileShelf(Shelf, [Book("alpha"), Book("beta"), Book("gamma") with { Summary = "What gamma teaches.", Tags = ["rag"] }, Book("delta")]);

        shelf.ShouldEndWith("- beta — Beta: A Book — Someone (2020)\n- gamma [rag] — What gamma teaches.\n- delta — Title of delta — Someone (2020)\n");
        shelf.ShouldContain("; 4 books -->");
        shelf.ShouldContain("- alpha [agents] — What alpha teaches.\n");
    }

    [Fact]
    public void A_book_that_is_gone_or_not_indexed_yet_is_not_on_the_shelf()
    {
        var shelf = BookPage.ReconcileShelf(Shelf, [Book("beta"), Book("converted-only") with { IndexedAt = null }]);

        shelf.ShouldNotContain("alpha");
        shelf.ShouldNotContain("converted-only");
        shelf.ShouldContain("- beta — Beta: A Book");
        shelf.ShouldContain("; 1 books -->");
    }

    [Fact]
    public void A_file_without_any_book_line_gets_the_books_at_its_end()
    {
        var shelf = BookPage.ReconcileShelf("# Library\n\n<!-- generated; 0 books -->\n\nOne line per book.\n\n", [Book("alpha")]);

        shelf.ShouldBe("# Library\n\n<!-- generated; 1 books -->\n\nOne line per book.\n\n- alpha — Title of alpha — Someone (2020)\n");
    }

    [Fact]
    public void A_list_item_in_the_text_that_is_not_a_shelf_line_is_left_alone()
    {
        var text = "# Library\n\n- note: this shelf is small\n- Alpha is not a slug\n\n- alpha — What alpha teaches.\n";

        BookPage.ReconcileShelf(text, [Book("alpha")]).ShouldBeSameAs(text);
    }

    private static Book Book(string slug) =>
        new(1, slug, "Title of " + slug, ["Someone"], 2020, "en", "sha-" + slug, "model", 3, DateTimeOffset.UnixEpoch);
}
