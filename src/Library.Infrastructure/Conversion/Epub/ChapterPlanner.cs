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
    /// <param name="bookTitle">Names the only chapter of a book whose table of contents names nothing.</param>
    public static IReadOnlyList<PlannedChapter> Plan(IReadOnlyList<string> spine, IReadOnlyList<NavEntry> navigation, string? bookTitle = null)
    {
        // The first table-of-contents entry for a document names the chapter it starts; later entries into the same
        // document are sections. Some producers (Project Gutenberg) point even the first entry at an anchor, so the
        // fragment is not what decides. A part entry that shares its file with the part's first chapter gives way
        // to the chapter: the part would otherwise swallow it.
        var starts = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var entry in navigation)
        {
            if (!starts.TryGetValue(entry.Href, out var first) || (IsDivider(first) && !IsDivider(entry.Title)))
            {
                starts[entry.Href] = entry.Title;
            }
        }

        var groups = new List<Group>();
        foreach (var document in spine)
        {
            if (starts.TryGetValue(document, out var title) || groups.Count == 0)
            {
                groups.Add(new Group(title, [document]));
            }
            else
            {
                groups[^1].Documents.Add(document);
            }
        }

        if (groups.Count < 2)
        {
            // The only chapter is the book: skipping it, or calling it front matter, would leave nothing to search.
            return groups
                .Select((g, i) => new PlannedChapter(i + 1, g.Title is null || IsSkippable(g.Title) ? bookTitle ?? "Text" : g.Title, g.Documents, SkipIndex: false))
                .ToList();
        }

        // "Part 1", "Part 2", "Part 3" with nothing between them are the chapters of a book that has no others, and
        // so are the numbered sections of one that calls its chapters sections. One such pair settles it for the
        // whole book: a divider page is never followed by another of its kind.
        var kinds = groups.Select(g => DividerKind(g.Name)).ToList();
        var chapterKinds = kinds.Where((kind, i) => kind is not null && i + 1 < kinds.Count && kinds[i + 1] == kind).ToHashSet();
        for (var i = 0; i < groups.Count; i++)
        {
            groups[i].IsChapter = chapterKinds.Contains(kinds[i]);
        }

        // A part divider ("Part 2 Summarization", "Appendixes") is a page of introduction with no number of its own;
        // it opens the chapter that follows so chapter numbers stay the book's. So does the epigraph under it.
        for (var i = groups.Count - 2; i >= 0; i--)
        {
            if (!IsDivider(groups[i].Name) || groups[i].IsChapter)
            {
                continue;
            }

            var epigraph = i + 2 < groups.Count && Epigraph().IsMatch(groups[i + 1].Name) && groups[i + 1].Number is null;
            for (var n = epigraph ? 2 : 1; n > 0; n--)
            {
                groups[i + 1].Documents.InsertRange(0, groups[i].Documents);
                groups.RemoveAt(i);
            }
        }

        var firstNumbered = groups.FindIndex(g => g.Number is not null);
        var result = new List<PlannedChapter>();
        var next = 1;
        if (firstNumbered > 0)
        {
            var front = groups.Take(firstNumbered).SelectMany(g => g.Documents).ToList();
            result.Add(new PlannedChapter(0, "Front matter", front, SkipIndex: true));
            groups.RemoveRange(0, firstNumbered);
        }

        foreach (var group in groups)
        {
            var ordinal = group.Number is { } number && number >= next ? number : next;
            result.Add(new PlannedChapter(ordinal, group.Name, group.Documents, IsSkippable(group.Name)));
            next = ordinal + 1;
        }

        return result;
    }

    private sealed class Group(string? title, List<string> documents)
    {
        public string? Title { get; } = title;

        public string Name => Title ?? "Front matter";

        public List<string> Documents { get; } = documents;

        /// <summary>A "Part 2" or "Section 13" that is a chapter of the book, not a divider page before one.</summary>
        public bool IsChapter { get; set; }

        public int? Number => ChapterNumber(Name) ?? (IsChapter ? ChapterNumber(Divider().Match(Name.Trim()).Groups["rest"].Value) : null);
    }

    private static string? DividerKind(string title)
    {
        var kind = Divider().Match(title.Trim()).Groups["kind"];
        return kind.Success ? kind.Value.ToLowerInvariant() : null;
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

    public static bool IsContents(string title) => Contents().IsMatch(title.Trim());

    [GeneratedRegex(@"^(?:(?:brief|detailed)\s+)?(?:table\s+of\s+)?contents\b", RegexOptions.IgnoreCase, BookText.MatchTimeout)]
    private static partial Regex Contents();

    [GeneratedRegex(@"^(?:(?<kind>part|section|unit)\s+(?<rest>(?:\d{1,2}|[IVXLCivxlc]{1,5}|one|two|three|four|five|six|seven|eight|nine|ten)\b.*)|appendi(?:x|ces|xes))$", RegexOptions.IgnoreCase, BookText.MatchTimeout)]
    private static partial Regex Divider();

    [GeneratedRegex(@"^[""\u201C\u00AB\u2018]", RegexOptions.None, BookText.MatchTimeout)]
    private static partial Regex Epigraph();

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

    [GeneratedRegex(@"^\s*(?<chapter>chapter\s+)?(?<num>\d{1,3}|[IVXLCivxlc]{1,7})(?:(?<after>[.:\u2013\u2014-])|(?=\s|$))", RegexOptions.IgnoreCase, BookText.MatchTimeout)]
    private static partial Regex LeadingNumber();

    // What closes a book. The name is the whole title, alone or joined to another ("Notes and References"): a title
    // that only begins with one is a chapter. "References and Borrowing" and "Index Funds" were left out of the
    // index, and in a PDF so was every chapter after them. The longer forms are listed, not guessed: "Index of
    // Names and Subjects" closes a book and "Index of Economic Freedom" is a chapter.
    private const string Reading = @"(?:\s+(?:and|&)\s+(?:further|suggested|recommended)\s+reading)?";

    internal const string BackMatterName =
        @"(?:(?:(?:subject|name|author|general)\s+)?index(?:\s+(?:of|to)\s+(?:first\s+lines|volume\s+\w+|\w+(?:\s+and\s+\w+)?))?"
        + @"|(?:(?:selected|annotated)\s+)?bibliography" + Reading
        + @"|references" + Reading
        + @"|(?:end)?notes(?:\s+(?:and|&)\s+sources|\s+to\s+(?:the\s+)?chapters?(?:\s+\w+)?)?"
        + @"|glossary(?:\s+of\s+(?:(?:\w+\s+)?terms|symbols|notation|acronyms|abbreviations))?)";

    internal const string Joined = @"(?:,?\s+and\s+|\s*[,&/]\s*)";

    // A footnote mark or the page number of a contents line may follow the name.
    internal const string TitleEnd = @"(?:\s*[*†‡]|\s+\d{1,4})?[.:]?$";

    private const string MatterName =
        @"(?:cover(?:\s+(?:page|image))?|(?:half[\s-]*)?title\s*page|copyright(?:\s+(?:page|notice|information|(?:and|&)\s+permissions))?|credits|dedication"
        + @"|(?:(?:brief|detailed)\s+)?contents(?:\s+(?:in\s+detail|in\s+brief|at\s+a\s+glance))?|table\s+of\s+contents|"
        + BackMatterName + @"|acknowledge?ments?(?:\s+(?:for|to)\s+the\s+\w+\s+edition)?|front\s+matter|colophon|eula)";

    // The second half are the titles that go on with a name: "Praise for …", "About the Author", "Copyright © 2024".
    [GeneratedRegex(
        "^(?:" + MatterName + "(?:" + Joined + MatterName + ")*" + TitleEnd
        + @"|copyright[\s,]*(?:©|\(c\)|\d{4})|praise\s+for\b|about\s+the\s+(?:authors?|cover|technical)\b|end\s+user\s+licen[cs]e\b|(?:the\s+)?(?:full\s+)?project\s+gutenberg\b|connect\s+with\s+dummies\b|also\s+by\b|other\s+books\s+by\b)",
        RegexOptions.IgnoreCase,
        BookText.MatchTimeout)]
    private static partial Regex Skippable();
}
