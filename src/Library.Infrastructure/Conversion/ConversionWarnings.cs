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

        var numbers = ChapterNumbers.Of(inOrder.Select(c => c.Title).ToList()).OfType<int>().ToList();
        if (numbers.Count > 0 && numbers[0] > 1)
        {
            warnings.Add(numbers[0] == 2
                ? "The first numbered chapter is chapter 2. If the book has a chapter 1, it is in the front matter, which is not searched."
                : string.Create(CultureInfo.InvariantCulture, $"The first numbered chapter is chapter {numbers[0]}. If the book has chapters 1 to {numbers[0] - 1}, they are in the front matter, which is not searched."));
        }

        var gaps = numbers.Zip(numbers.Skip(1)).Where(pair => pair.Second > pair.First + 1).ToList();
        foreach (var (before, after) in gaps.Take(Named))
        {
            var missing = after - before == 2
                ? string.Create(CultureInfo.InvariantCulture, $"Chapter {before + 1} was")
                : string.Create(CultureInfo.InvariantCulture, $"Chapters {before + 1} to {after - 1} were");
            warnings.Add(string.Create(CultureInfo.InvariantCulture, $"{missing} not found between chapters {before} and {after}; the text is probably at the end of chapter {before}."));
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

    internal const string NoChapterNumbers = "No chapter numbers were found; the book is cut at its top-level headings.";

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
