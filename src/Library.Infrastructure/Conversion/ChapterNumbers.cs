using Library.Infrastructure.Conversion.Epub;

namespace Library.Infrastructure.Conversion;

internal static class ChapterNumbers
{
    /// <summary>
    /// The number the book gives each chapter, read from the titles in book order; null where a title has none.
    /// A number counts only when it is higher than the one before: "3 Ways to Fail" after chapter 12 is a title.
    /// </summary>
    public static IReadOnlyList<int?> Of(IReadOnlyList<string> titles)
    {
        var numbers = new int?[titles.Count];
        int? last = null;
        for (var i = 0; i < titles.Count; i++)
        {
            if (ChapterPlanner.ChapterNumber(titles[i]) is { } number && (last is null || number > last))
            {
                numbers[i] = number;
                last = number;
            }
        }

        return numbers;
    }
}
