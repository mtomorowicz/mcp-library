using System.Text.RegularExpressions;

namespace Library.Infrastructure.Conversion.Epub;

/// <summary>One output chapter: a title and the spine documents that make it up, in reading order.</summary>
public sealed record PlannedChapter(int Ordinal, string Title, IReadOnlyList<string> Documents, bool SkipIndex);

/// <summary>
/// Groups spine documents into chapters using the top-level table of contents. Everything before the first numbered
/// chapter is merged into one front-matter chapter (ordinal 0, not indexed); numbered chapters keep the book's own
/// numbers so citations read "ch. 3" the way the book does; unreferenced documents join the chapter before them.
/// </summary>
public static partial class ChapterPlanner
{
    public static IReadOnlyList<PlannedChapter> Plan(IReadOnlyList<string> spine, IReadOnlyList<NavEntry> navigation)
    {
        // The first table-of-contents entry for a document names the chapter it starts; later entries into the same
        // document are sections. Some producers (Project Gutenberg) point even the first entry at an anchor, so the
        // fragment is not what decides.
        var starts = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var entry in navigation)
        {
            starts.TryAdd(entry.Href, entry.Title);
        }

        var groups = new List<(string Title, List<string> Documents)>();
        foreach (var document in spine)
        {
            if (starts.TryGetValue(document, out var title) || groups.Count == 0)
            {
                groups.Add((title ?? "Front matter", [document]));
            }
            else
            {
                groups[^1].Documents.Add(document);
            }
        }

        // A part divider ("Part 2 Summarization", "Appendixes") is a page of introduction with no number of its own;
        // it opens the chapter that follows so chapter numbers stay the book's.
        for (var i = groups.Count - 2; i >= 0; i--)
        {
            if (IsDivider(groups[i].Title))
            {
                groups[i + 1].Documents.InsertRange(0, groups[i].Documents);
                groups.RemoveAt(i);
            }
        }

        if (groups.Count < 2)
        {
            return groups.Select((g, i) => new PlannedChapter(i + 1, g.Title, g.Documents, IsSkippable(g.Title))).ToList();
        }

        var firstNumbered = groups.FindIndex(g => ChapterNumber(g.Title) is not null);
        var result = new List<PlannedChapter>();
        var next = 1;
        if (firstNumbered > 0)
        {
            var front = groups.Take(firstNumbered).SelectMany(g => g.Documents).ToList();
            result.Add(new PlannedChapter(0, "Front matter", front, SkipIndex: true));
            groups.RemoveRange(0, firstNumbered);
        }

        foreach (var (title, documents) in groups)
        {
            var number = ChapterNumber(title);
            var ordinal = number is not null && number >= next ? number.Value : next;
            result.Add(new PlannedChapter(ordinal, title, documents, IsSkippable(title)));
            next = ordinal + 1;
        }

        return result;
    }

    /// <summary>Leading chapter number: "3 Title", "Chapter 3", "3. Title" or roman "Chapter IV".</summary>
    public static int? ChapterNumber(string title)
    {
        var m = LeadingNumber().Match(title);
        if (!m.Success)
        {
            return null;
        }

        var token = m.Groups["num"].Value;
        if (int.TryParse(token, out var n))
        {
            return n;
        }

        // A roman numeral is only a chapter number when the title says "Chapter IV" or is set like "IV. Title";
        // otherwise "I think" or "Mix" style words would count.
        var explicitChapter = m.Groups["chapter"].Success;
        var punctuated = m.Groups["after"].Success;
        var upper = token.All(char.IsUpper);
        var value = explicitChapter || (upper && punctuated) ? RomanToInt(token.ToUpperInvariant()) : null;

        // "C. Practical issues" and "D. Proofs" are appendix letters, not chapters 100 and 500; a book with fifty
        // roman-numbered chapters says "Chapter L".
        return value > 50 && !explicitChapter ? null : value;
    }

    public static bool IsSkippable(string title) => Skippable().IsMatch(title.Trim());

    public static bool IsDivider(string title) => Divider().IsMatch(title.Trim());

    [GeneratedRegex(@"^(?:(?:part|section|unit)\s+(?:\d{1,2}|[IVXLCivxlc]{1,5}|one|two|three|four|five|six|seven|eight|nine|ten)\b.*|appendi(?:x|ces|xes))$", RegexOptions.IgnoreCase)]
    private static partial Regex Divider();

    private static int? RomanToInt(string roman)
    {
        var values = new Dictionary<char, int> { ['I'] = 1, ['V'] = 5, ['X'] = 10, ['L'] = 50, ['C'] = 100 };
        var total = 0;
        for (var i = 0; i < roman.Length; i++)
        {
            if (!values.TryGetValue(roman[i], out var value))
            {
                return null;
            }

            var isSubtractive = i + 1 < roman.Length && values[roman[i + 1]] > value;
            total += isSubtractive ? -value : value;
        }

        return total > 0 ? total : null;
    }

    [GeneratedRegex(@"^\s*(?<chapter>chapter\s+)?(?<num>\d{1,3}|[IVXLCivxlc]{1,7})(?:(?<after>[.:\u2013\u2014-])|(?=\s|$))", RegexOptions.IgnoreCase)]
    private static partial Regex LeadingNumber();

    [GeneratedRegex(@"^(?:cover|title\s*page|copyright|dedication|(?:brief\s+)?contents|table\s+of\s+contents|index|bibliography|references|notes|glossary|acknowledg\w*|praise\s+for|about\s+the\s+(?:authors?|cover|technical)|front\s+matter|colophon|end\s+user\s+licen[cs]e|eula|connect\s+with\s+dummies|also\s+by|other\s+books\s+by)\b", RegexOptions.IgnoreCase)]
    private static partial Regex Skippable();
}
