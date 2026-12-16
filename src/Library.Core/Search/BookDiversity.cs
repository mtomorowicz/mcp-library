namespace Library.Core.Search;

/// <summary>Keeps a result from being one book's chapter repeated: at most <c>perBook</c> hits per book, the rest of the budget from the next-best books in ranked order.</summary>
public static class BookDiversity
{
    public static List<T> Cap<T>(IEnumerable<T> ranked, Func<T, string> bookOf, int perBook, int topK)
    {
        ArgumentNullException.ThrowIfNull(ranked);
        ArgumentNullException.ThrowIfNull(bookOf);
        ArgumentOutOfRangeException.ThrowIfLessThan(topK, 1);

        var taken = new List<T>(topK);
        var perBookCount = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (var item in ranked)
        {
            var book = bookOf(item);
            var count = perBookCount.GetValueOrDefault(book);
            if (perBook > 0 && count >= perBook)
            {
                continue;
            }

            perBookCount[book] = count + 1;
            taken.Add(item);
            if (taken.Count == topK)
            {
                break;
            }
        }

        return taken;
    }
}
