using Library.Infrastructure.Conversion.Epub;

namespace Library.Infrastructure.Conversion;

internal static class ChapterNumbers
{
    // Books count one chapter at a time, and a chapter may be missing.
    private const int Step = 2;

    // The number the book gives each chapter, read from the titles in book order; null where a title has none.
    // A number counts when it goes on from the one before: "3 Ways to Fail" after chapter 12 is a title, and so is
    // "24 Hours Later" after chapter 2, unless the book goes on with 25.
    public static IReadOnlyList<int?> Of(IReadOnlyList<string> titles)
    {
        var read = titles.Select(ChapterPlanner.ChapterNumber).ToList();
        var numbers = new int?[titles.Count];
        var last = 0;
        for (var i = 0; i < titles.Count; i++)
        {
            if (read[i] is not { } number || number <= last)
            {
                continue;
            }

            if (number <= last + Step || read.Skip(i + 1).FirstOrDefault(n => n is not null) == number + 1)
            {
                numbers[i] = number;
                last = number;
            }
        }

        return numbers;
    }
}
