using Library.Core.Search;

namespace Library.Core.Tests.Search;

public sealed class BookDiversityTests
{
    [Fact]
    public void Caps_each_book_and_fills_the_budget_from_the_next_books_in_rank_order()
    {
        var ranked = new[] { "a1", "a2", "a3", "a4", "b1", "a5", "c1", "b2" };

        BookDiversity.Cap(ranked, h => h[..1], perBook: 3, topK: 6).ShouldBe(["a1", "a2", "a3", "b1", "c1", "b2"]);
        BookDiversity.Cap(ranked, h => h[..1], perBook: 1, topK: 6).ShouldBe(["a1", "b1", "c1"]);
        BookDiversity.Cap(ranked, h => h[..1], perBook: 0, topK: 5).ShouldBe(["a1", "a2", "a3", "a4", "b1"]);
    }

    [Fact]
    public void Book_names_compare_case_insensitively_and_a_short_list_is_returned_whole()
    {
        BookDiversity.Cap(["Alpha", "alpha", "ALPHA"], h => h, perBook: 2, topK: 10).ShouldBe(["Alpha", "alpha"]);
        BookDiversity.Cap(Array.Empty<string>(), h => h, perBook: 3, topK: 3).ShouldBeEmpty();
        Should.Throw<ArgumentOutOfRangeException>(() => BookDiversity.Cap(["x"], h => h, perBook: 3, topK: 0));
    }
}
