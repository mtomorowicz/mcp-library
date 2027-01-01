using System.Globalization;
using Library.Core.Model;

namespace Library.Infrastructure.Conversion;

/// <summary>What a conversion dropped or guessed, as sentences for the person who added the book.</summary>
public static class ConversionWarnings
{
    private const int AlmostNoText = 100;
    private const double LargeFrontMatter = 0.2;
    private const int Named = 3;

    /// <summary>The warnings of a conversion; for a book converted before they were recorded, what its chapters show.</summary>
    public static IReadOnlyList<string> Of(BookManifest manifest) => manifest.Warnings ?? ForChapters(manifest.Chapters);

    public static IReadOnlyList<string> ForChapters(IReadOnlyList<ConvertedChapter> chapters)
    {
        var warnings = new List<string>();
        var inOrder = chapters.OrderBy(c => c.Ordinal).ToList();
        var searched = inOrder.Where(c => !c.SkipIndex).ToList();
        if (searched.Count == 0)
        {
            warnings.Add("Nothing in the book is searched: every chapter reads as front or back matter.");
            return warnings;
        }

        if (searched.Count == 1 && searched[0].Tokens > 20_000)
        {
            warnings.Add("No chapters were found: the text of the book is one chapter.");
        }

        // Where a searched chapter without a number stands in the place of a missing one, that chapter is the likely
        // answer (its numeral was lost), not the front matter or the end of the chapter before.
        var numbers = ChapterNumbers.Of(inOrder.Select(c => c.Title).ToList());
        var numbered = Enumerable.Range(0, inOrder.Count).Where(i => numbers[i] is not null).Select(i => (At: i, Number: numbers[i]!.Value)).ToList();
        if (numbered.Count > 0 && numbered[0].Number > 1 && inOrder.Take(numbered[0].At).All(c => c.SkipIndex))
        {
            var first = numbered[0].Number;
            warnings.Add(first == 2
                ? "The first numbered chapter is chapter 2. If the book has a chapter 1, it is in the front matter, which is not searched."
                : string.Create(CultureInfo.InvariantCulture, $"The first numbered chapter is chapter {first}. If the book has chapters 1 to {first - 1}, they are in the front matter, which is not searched."));
        }

        var gaps = numbered.Zip(numbered.Skip(1)).Where(pair => pair.Second.Number > pair.First.Number + 1).ToList();
        foreach (var (before, after) in gaps.Take(Named))
        {
            var missing = after.Number - before.Number == 2
                ? string.Create(CultureInfo.InvariantCulture, $"Chapter {before.Number + 1} was")
                : string.Create(CultureInfo.InvariantCulture, $"Chapters {before.Number + 1} to {after.Number - 1} were");
            var unnumbered = inOrder.Skip(before.At + 1).Take(after.At - before.At - 1).Any(c => !c.SkipIndex);
            warnings.Add(string.Create(
                CultureInfo.InvariantCulture,
                $"{missing} not found between chapters {before.Number} and {after.Number}; {(unnumbered ? "a chapter without a number stands between them and may be it" : $"the text is probably at the end of chapter {before.Number}")}."));
        }

        if (gaps.Count > Named)
        {
            warnings.Add(string.Create(CultureInfo.InvariantCulture, $"Chapter numbers are missing in {gaps.Count - Named} more places."));
        }

        var total = inOrder.Sum(c => (long)c.Tokens);
        if (inOrder[0] is { Ordinal: 0, SkipIndex: true } front && total > 0 && front.Tokens > total * LargeFrontMatter)
        {
            warnings.Add(string.Create(
                CultureInfo.InvariantCulture,
                $"The front matter is {100.0 * front.Tokens / total:F0} % of the book ({front.Tokens:N0} tokens) and is not searched; a chapter without a number may be inside it."));
        }

        var thin = searched.Where(c => c.Tokens < AlmostNoText).ToList();
        foreach (var chapter in thin.Take(Named))
        {
            warnings.Add(string.Create(CultureInfo.InvariantCulture, $"Chapter {chapter.Ordinal} \"{chapter.Title}\" has almost no text ({chapter.Tokens} tokens)."));
        }

        if (thin.Count > Named)
        {
            warnings.Add(string.Create(CultureInfo.InvariantCulture, $"{thin.Count - Named} more chapters have almost no text."));
        }

        return warnings;
    }

    internal static string TablesLost(IReadOnlyList<(int Ordinal, int Count)> chapters) => string.Create(
        CultureInfo.InvariantCulture,
        $"{Count(chapters.Sum(c => c.Count), "table")} could not be kept as text; \"[TABLE]\" stands in their place in {Chapters(chapters.Select(c => c.Ordinal).ToList())}.");

    internal static string MissingDocuments(int count) =>
        $"{Count(count, "file")} of the book's reading order {(count == 1 ? "is" : "are")} not in the book; that text is missing from the conversion.";

    internal const string NoTableOfContents = "The book has no table of contents; its chapters are cut at the first heading of each file.";

    internal const string NoChapterNumbers = "No chapter title has a number, so where the chapters begin was judged from the headings alone.";

    internal static string LanguageFromText(string language) =>
        $"The book does not name its language; \"{language}\" was read from its text. Correct \"language\" in book.json if that is wrong.";

    internal static string LanguageUndecided(string language) =>
        $"The language of the text could not be told; \"{language}\" is assumed. Correct \"language\" in book.json if that is wrong.";

    private static string Count(int count, string noun) => string.Create(CultureInfo.InvariantCulture, $"{count} {noun}{(count == 1 ? "" : "s")}");

    private static string Chapters(List<int> ordinals) =>
        (ordinals.Count == 1 ? "chapter " : "chapters ")
        + string.Join(", ", ordinals.Take(8).Select(o => o.ToString(CultureInfo.InvariantCulture)))
        + (ordinals.Count > 8 ? string.Create(CultureInfo.InvariantCulture, $" and {ordinals.Count - 8} more") : "");
}
