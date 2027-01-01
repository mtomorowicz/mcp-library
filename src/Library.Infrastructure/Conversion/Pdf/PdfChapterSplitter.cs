using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Library.Core.Chunking;
using Library.Infrastructure.Conversion.Epub;

namespace Library.Infrastructure.Conversion.Pdf;

/// <param name="Markdown">Chapter body with the chapter heading as its only level-one heading.</param>
/// <param name="SourcePages">"first-last" 1-based pages of the original.</param>
public sealed record PdfChapter(int Ordinal, string Title, string Markdown, bool SkipIndex, string SourcePages);

/// <summary>
/// Cuts marker's single Markdown stream into chapters, with the same front-matter, numbering and part-divider
/// rules as the EPUB planner. A PDF gives weaker signals than a table of contents: heading levels are unreliable
/// (marker often emits every heading as level two), chapter numbers are often typeset as artwork and lost, and
/// section numbers get split from their titles. So titles decide, split headings are stitched back together, a
/// heading followed by "This chapter covers" opens a chapter, and a chapter without a number takes it from its
/// first numbered section.
/// </summary>
public static partial class PdfChapterSplitter
{
    private sealed record HeadingInfo(string Title, int Level, int Line);

    /// <param name="Chapter">False for a part divider or a front- or back-matter heading, which say nothing about where chapters begin.</param>
    private sealed record Start(HeadingInfo Heading, int? Number, string? Appendix, bool Explicit, bool Chapter = true);

    public static IReadOnlyList<PdfChapter> Split(IReadOnlyList<PagedLine> input)
    {
        var lines = StitchHeadings(input);
        var headings = WithoutContentsEntries(FindHeadings(lines), lines);
        var starts = FindStarts(lines, headings);
        AddStartsForUnnamedUnits(headings, starts);
        if (!starts.Any(s => s.Chapter))
        {
            // No numbering and no chapter opening anywhere: the top-level headings are the chapters. "Contents" or
            // "Copyright" being found must not stop that, or the whole book lands in that one unindexed chapter.
            var found = starts.Select(s => s.Heading.Line).ToHashSet();
            starts.AddRange(TopLevelHeadings(headings.Where(h => !found.Contains(h.Line)).ToList()).Select(h => new Start(h, null, null, false)));
            starts.Sort((x, y) => x.Heading.Line.CompareTo(y.Heading.Line));
        }

        var blocks = new List<(string Title, int? Number, int From, int To, int? HeadingLine)>();
        if (starts.Count == 0 || starts[0].Heading.Line > 0)
        {
            var to = starts.Count == 0 ? lines.Count : starts[0].Heading.Line;
            if (!IsBlank(lines, 0, to))
            {
                blocks.Add(("Front matter", null, 0, to, null));
            }
        }

        for (var i = 0; i < starts.Count; i++)
        {
            var start = starts[i];
            var to = i + 1 < starts.Count ? starts[i + 1].Heading.Line : lines.Count;
            var number = start.Number ?? FirstSectionNumber(headings, start.Heading.Line, to);
            blocks.Add((TitleFor(start, number), number, start.Heading.Line, to, start.Heading.Line));
        }

        for (var i = blocks.Count - 2; i >= 0; i--)
        {
            if (ChapterPlanner.IsDivider(blocks[i].Title))
            {
                blocks[i + 1] = (blocks[i + 1].Title, blocks[i + 1].Number, blocks[i].From, blocks[i + 1].To, blocks[i + 1].HeadingLine);
                blocks.RemoveAt(i);
            }
        }

        var result = new List<PdfChapter>();
        var next = 1;
        var firstNumbered = blocks.FindIndex(b => b.Number is not null);
        if (firstNumbered > 0)
        {
            result.Add(Build(0, "Front matter", lines, blocks[0].From, blocks[firstNumbered - 1].To, skipIndex: true, headingLine: null));
            blocks.RemoveRange(0, firstNumbered);
        }

        var named = RestoreNumerals(blocks.Select(b => (b.Title, b.Number)).ToList(), next);
        for (var i = 0; i < blocks.Count; i++)
        {
            var (title, number) = named[i];
            var ordinal = number is not null && number >= next ? number.Value : next;
            result.Add(Build(ordinal, title, lines, blocks[i].From, blocks[i].To, ChapterPlanner.IsSkippable(title), blocks[i].HeadingLine));
            next = ordinal + 1;
        }

        return result;
    }

    // A chapter numeral set large beside a two-line heading is read by marker into the heading: glued to the first
    // word ("1Starting"), without its tens digit ("0Unification" for chapter 10), with its digits apart ("1 4Third")
    // or once more on the second line ("6 Combinatorial 6 algorithms"). The chapter's place says which number it
    // is. Such damage is the style of a whole book, so fewer than three damaged titles are left as they are: one
    // "3D Graphics" in third place is a title.
    internal static List<(string Title, int? Number)> RestoreNumerals(List<(string Title, int? Number)> chapters, int first)
    {
        var restored = new List<(string Title, int? Number)>(chapters.Count);
        var damaged = 0;
        var next = first;
        foreach (var (title, number) in chapters)
        {
            var expected = number is not null && number >= next ? number.Value : next;
            var (repaired, changed) = RestoreNumeral(title, expected);
            restored.Add(changed ? (repaired, expected) : (title, number));
            damaged += changed ? 1 : 0;
            next = expected + 1;
        }

        return damaged >= 3 ? restored : chapters;
    }

    private static (string Title, bool Changed) RestoreNumeral(string title, int expected)
    {
        var match = DrawnNumeral().Match(title);
        var want = expected.ToString(CultureInfo.InvariantCulture);
        var digits = match.Groups["lead"].Value.Replace(" ", "", StringComparison.Ordinal);
        if (!match.Success || !want.EndsWith(digits, StringComparison.Ordinal))
        {
            return (title, false);
        }

        // The whole numeral again, or the digit that is missing in front, stands alone inside the title.
        var stray = digits == want ? want : want[..^digits.Length];
        var rest = match.Groups["rest"].Value;
        var at = (" " + rest + " ").IndexOf(" " + stray + " ", StringComparison.Ordinal);
        var cleaned = at <= 0 ? rest : (rest[..(at - 1)] + rest[Math.Min(rest.Length, at + stray.Length)..]).Trim();

        // "3 Title" in thirteenth place is what a book does that numbers its chapters anew in every part.
        var wellFormed = match.Groups["gap"].Length == 1 && digits.Length == match.Groups["lead"].Length;
        return wellFormed && cleaned == rest ? (title, false) : ($"{want} {cleaned}", true);
    }

    /// <summary>The chapter title as the book numbers it, without the numeral or letter marker typeset beside it.</summary>
    private static string TitleFor(Start start, int? number)
    {
        var title = start.Heading.Title;
        var marker = start.Appendix ?? number?.ToString(CultureInfo.InvariantCulture);
        // "Chapter 3" alone is the title: the 3 is not a numeral typeset beside one.
        if (marker is not null && title.Length > marker.Length + 1 && title.EndsWith(" " + marker, StringComparison.Ordinal) && !ChapterMarker().IsMatch(title))
        {
            title = title[..^(marker.Length + 1)].TrimEnd();
        }

        if (start.Appendix is not null && !Appendix().IsMatch(title))
        {
            var lettered = title.StartsWith(start.Appendix + " ", StringComparison.Ordinal) ? title[(start.Appendix.Length + 1)..].TrimStart() : title;
            return $"Appendix {start.Appendix} {lettered}";
        }

        if (number is not null && !start.Explicit && !StartsWithDigit(title))
        {
            return string.Create(CultureInfo.InvariantCulture, $"{number} {title}");
        }

        return title;
    }

    /// <summary>
    /// Section numbering reveals chapters and appendices whose title heading carried no other signal (a chapter
    /// numeral drawn as artwork, an appendix letter marker lost): the unit changes from B.x to C.1 and no start
    /// was found in between, so the last plausible heading before C.1 becomes the start.
    /// </summary>
    private static void AddStartsForUnnamedUnits(List<HeadingInfo> headings, List<Start> starts)
    {
        var previousUnitEnd = 0;
        string? currentUnit = null;
        var known = starts.Select(s => s.Appendix ?? s.Number?.ToString(CultureInfo.InvariantCulture)).Where(u => u is not null).ToHashSet(StringComparer.Ordinal);
        foreach (var heading in headings)
        {
            var section = Subsection().Match(heading.Title);
            if (!section.Success)
            {
                continue;
            }

            var unit = section.Groups["chapter"].Value;
            if (unit == currentUnit)
            {
                previousUnitEnd = heading.Line;
                continue;
            }

            var hasStart = starts.Any(s => s.Chapter && s.Heading.Line > previousUnitEnd && s.Heading.Line < heading.Line);
            if (!hasStart && !known.Contains(unit))
            {
                var candidate = headings.LastOrDefault(h =>
                    h.Line > previousUnitEnd && h.Line < heading.Line
                    && !Subsection().IsMatch(h.Title)
                    && !ChapterOpening().IsMatch(h.Title)
                    && !Boilerplate().IsMatch(h.Title)
                    && h.Title.Contains(' ', StringComparison.Ordinal));
                if (candidate is not null)
                {
                    var isLetter = !char.IsAsciiDigit(unit[0]);
                    starts.Add(new Start(candidate, isLetter ? null : int.Parse(unit, CultureInfo.InvariantCulture), isLetter ? unit : null, false));
                    known.Add(unit);
                }
            }

            currentUnit = unit;
            previousUnitEnd = heading.Line;
        }

        starts.Sort((x, y) => x.Heading.Line.CompareTo(y.Heading.Line));
    }

    /// <summary>
    /// The table of contents, when marker renders its lines as headings, looks like a run of chapter openings
    /// ("1 Survival of the sharpest 3", "1.1 An evolving language 3") and used to yield one stub chapter per
    /// entry. Two signals remove them from the headings the chapter rules see: after a "contents" heading,
    /// every heading that still looks like a contents line (a trailing page number, a bare number, dot leaders,
    /// a part divider followed by another such line); and anywhere, a run of two or more such headings with no
    /// body text between them. A single title that happens to end in a number ("Designing software with
    /// ChatGPT 3") is left alone, and so are short ones such as "Part 3" or "C# 6". The "contents" heading itself stays, so the pages remain front matter.
    /// </summary>
    private static List<HeadingInfo> WithoutContentsEntries(List<HeadingInfo> headings, List<PagedLine> lines)
    {
        var drop = new bool[headings.Count];
        var inContents = false;
        for (var i = 0; i < headings.Count; i++)
        {
            var title = headings[i].Title;
            if (ContentsTitle().IsMatch(title))
            {
                inContents = true;
                continue;
            }

            // A title directly under a bare number that was an entry is the rest of that entry.
            var underNumber = i > 0 && drop[i - 1] && BareNumber().IsMatch(headings[i - 1].Title)
                && WordCount(lines, headings[i - 1].Line + 1, headings[i].Line) == 0;
            if (inContents && (IsContentsEntry(title) || underNumber || (ChapterPlanner.IsDivider(title) && i + 1 < headings.Count && IsContentsEntry(headings[i + 1].Title))))
            {
                drop[i] = true;
                continue;
            }

            inContents = false;
        }

        var runStart = -1;
        for (var i = 0; i <= headings.Count; i++)
        {
            var continues = i < headings.Count
                && IsContentsEntry(headings[i].Title)
                && (runStart < 0 || WordCount(lines, headings[i - 1].Line + 1, headings[i].Line) < ContentsRunGapWords);
            if (continues)
            {
                runStart = runStart < 0 ? i : runStart;
                continue;
            }

            if (runStart >= 0 && i - runStart >= 2)
            {
                for (var j = runStart; j < i; j++)
                {
                    drop[j] = true;
                }
            }

            runStart = i < headings.Count && IsContentsEntry(headings[i].Title) ? i : -1;
        }

        return headings.Where((_, i) => !drop[i]).ToList();
    }

    private static bool IsContentsEntry(string title) =>
        TrailingPageNumber().IsMatch(title) || BareNumber().IsMatch(title) || DotLeaders().IsMatch(title);

    private const int ContentsRunGapWords = 20;

    private static int WordCount(List<PagedLine> lines, int from, int to)
    {
        var words = 0;
        for (var i = from; i < to; i++)
        {
            words += lines[i].Text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Length;
        }

        return words;
    }

    internal static bool IsChapterTitle(string title)
    {
        var trimmed = title.Trim();
        if (Subsection().IsMatch(trimmed))
        {
            return false;
        }

        return ChapterNumber(trimmed) is not null
            || Appendix().IsMatch(trimmed)
            || ChapterPlanner.IsDivider(trimmed)
            || ChapterPlanner.IsSkippable(trimmed);
    }

    private static int? ChapterNumber(string title) =>
        Subsection().IsMatch(title.Trim()) ? null : ChapterPlanner.ChapterNumber(title);

    private static List<Start> FindStarts(List<PagedLine> lines, List<HeadingInfo> headings)
    {
        var starts = new List<Start>();
        var last = 0;
        var appendices = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var inBackMatter = false;
        char? nextLetter = null;
        for (var index = 0; index < headings.Count; index++)
        {
            var heading = headings[index];
            var title = heading.Title;
            if (Subsection().IsMatch(title))
            {
                continue;
            }

            // Under a heading "Appendix" the appendices are "A The Grammar", "B The Translation": a letter and a
            // title, in order. Read as a chapter number "C" would be the hundredth chapter and "I" the first.
            if (nextLetter is not null && LetteredAppendix().Match(title) is { Success: true } lettered && lettered.Groups["letter"].Value[0] == nextLetter)
            {
                appendices.Add(lettered.Groups["letter"].Value);
                starts.Add(new Start(heading, null, lettered.Groups["letter"].Value, false));
                nextLetter = (char)(nextLetter.Value + 1);
                continue;
            }

            var number = ChapterNumber(title);
            if (number is not null)
            {
                // Books count forward one chapter at a time; "Chapter 2" under the references, or a garbled
                // "15 0 2 G Google it", is not a chapter opening.
                // A numbered heading still inside the previous chapter's sections ("4 Invalid" from a code sample
                // between 3.3.2 and 3.3.3) is not a chapter opening either.
                var nextSection = FirstSectionNumber(headings, heading.Line, int.MaxValue);
                if (number > last && number <= last + 2 && !inBackMatter && !(nextSection < number))
                {
                    starts.Add(new Start(heading, number, null, true));
                    last = number.Value;
                    nextLetter = null;
                }

                continue;
            }

            var appendix = Appendix().Match(title);
            if (appendix.Success)
            {
                // The book writes "Appendix A"; a heading "A Note on Versions" in it is a heading.
                nextLetter = null;
                if (appendices.Add(appendix.Groups["letter"].Value) && !inBackMatter)
                {
                    starts.Add(new Start(heading, null, appendix.Groups["letter"].Value, false));
                }

                continue;
            }

            if (ChapterPlanner.IsDivider(title) || (ChapterPlanner.IsSkippable(title) && !SectionName().IsMatch(title)))
            {
                // "References" closing every chapter is a section of that chapter; only the last one, with no
                // chapter after it, is the book's back matter.
                if (last > 0 && !inBackMatter && ClosesChapter(headings, heading, last))
                {
                    continue;
                }

                starts.Add(new Start(heading, null, null, false, Chapter: false));
                if (AppendixDivider().IsMatch(title) && appendices.Count == 0 && LetteredAppendicesFollow(headings, index))
                {
                    // The references may come before the appendices; what follows this heading is the book again.
                    nextLetter = 'A';
                    inBackMatter = false;
                }
                else
                {
                    nextLetter = BackMatter().IsMatch(title) ? null : nextLetter;
                    inBackMatter = inBackMatter || (last > 0 && BackMatter().IsMatch(title));
                }

                continue;
            }

            // The boilerplate heading itself ("This chapter covers") is never the chapter title.
            if (!inBackMatter && !ChapterOpening().IsMatch(title) && OpensChapter(lines, heading.Line))
            {
                starts.Add(new Start(heading, null, null, false));
                var inferred = FirstSectionNumber(headings, heading.Line, int.MaxValue);
                if (inferred > last)
                {
                    last = inferred.Value;
                }
            }
        }

        return starts;
    }

    /// <summary>
    /// "A …" directly under the heading and a "B …" somewhere after it. One of the two alone is a title that happens
    /// to start with the article ("A Brief History") or a contents entry "Appendix" with the book still to come.
    /// </summary>
    private static bool LetteredAppendicesFollow(List<HeadingInfo> headings, int divider)
    {
        var next = headings.FindIndex(divider + 1, h => !Subsection().IsMatch(h.Title));
        return next >= 0
            && LetteredAppendix().Match(headings[next].Title) is { Success: true } first && first.Groups["letter"].Value == "A"
            && headings.Skip(next + 1).Any(h => LetteredAppendix().Match(h.Title) is { Success: true } second && second.Groups["letter"].Value == "B");
    }

    private static bool ClosesChapter(List<HeadingInfo> headings, HeadingInfo heading, int lastChapter)
    {
        if (!BackMatter().IsMatch(heading.Title))
        {
            return false;
        }

        var repeated = headings.Count(h => string.Equals(h.Title, heading.Title, StringComparison.OrdinalIgnoreCase)) > 1;
        return repeated && headings.Any(h => h.Line > heading.Line && ChapterNumber(h.Title) == lastChapter + 1);
    }

    /// <summary>A heading directly followed by chapter-opening boilerplate such as "This chapter covers".</summary>
    private static bool OpensChapter(List<PagedLine> lines, int headingLine)
    {
        var seen = 0;
        for (var i = headingLine + 1; i < lines.Count && seen < 3; i++)
        {
            var text = lines[i].Text.Trim();
            if (text.Length == 0)
            {
                continue;
            }

            if (ChapterOpening().IsMatch(text))
            {
                return true;
            }

            // Another heading first: whatever follows belongs to it, not to the candidate.
            if (MarkdownSections.HeadingOf(text) is not null)
            {
                return false;
            }

            seen++;
        }

        return false;
    }

    private static int? FirstSectionNumber(List<HeadingInfo> headings, int from, int to)
    {
        foreach (var heading in headings)
        {
            if (heading.Line <= from || heading.Line >= to)
            {
                continue;
            }

            var match = Subsection().Match(heading.Title);
            if (match.Success && int.TryParse(match.Groups["chapter"].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var number))
            {
                return number;
            }
        }

        return null;
    }

    /// <summary>
    /// Rejoins headings marker broke apart: a bare "1.1" followed by its title, and a title wrapped over two
    /// heading lines ("AI mastery:" / "Essential techniques," / "Part 1").
    /// </summary>
    private static List<PagedLine> StitchHeadings(IReadOnlyList<PagedLine> input)
    {
        var lines = input.ToList();
        var fence = default(MarkdownFence);
        for (var i = 0; i < lines.Count; i++)
        {
            var text = lines[i].Text;
            if (fence.Read(text) || fence.IsOpen || MarkdownSections.HeadingOf(text) is not { } heading)
            {
                continue;
            }

            var title = heading.Title;
            if (TypesetMaths.IsFormula(title))
            {
                // A line of a specification set on its own is not the title of what follows it.
                lines[i] = new PagedLine(title, lines[i].Page);
                continue;
            }

            var hashes = new string('#', heading.Level);
            var merged = false;
            if (ChapterMarker().IsMatch(title) && TitleOfChapterMarker(lines, i) is var (titleLine, chapterTitle))
            {
                title = title + " " + chapterTitle;
                lines.RemoveRange(i + 1, titleLine - i);
                merged = true;
            }

            while (NumberOnly().IsMatch(title) || title.EndsWith(':') || title.EndsWith(','))
            {
                var nextIndex = NextContentLine(lines, i);
                if (nextIndex < 0)
                {
                    break;
                }

                var nextText = lines[nextIndex].Text.Trim();
                if (MarkdownSections.HeadingOf(nextText) is { } nextHeading)
                {
                    title = title + " " + nextHeading.Title;
                }
                else if (!NumberOnly().IsMatch(title) && ContinuesTitle(nextText))
                {
                    title = title + " " + nextText;
                }
                else
                {
                    break;
                }

                lines.RemoveRange(i + 1, nextIndex - i);
                merged = true;
            }

            if (merged)
            {
                lines[i] = new PagedLine(hashes + " " + title.TrimEnd(',', ':'), lines[i].Page);
            }
        }

        return lines;
    }

    /// <summary>
    /// "Chapter 1" or a bare "1" set as a heading of its own, with the chapter's title as the heading under it. A
    /// list of such pairs is a table of contents, whose numbers are left for the contents rules to drop.
    /// </summary>
    private static (int Line, string Title)? TitleOfChapterMarker(List<PagedLine> lines, int marker)
    {
        var titleLine = NextContentLine(lines, marker);
        if (titleLine < 0 || MarkdownSections.HeadingOf(lines[titleLine].Text.Trim()) is not { } next)
        {
            return null;
        }

        var title = next.Title;
        if (char.IsAsciiDigit(title[0]) || ChapterMarker().IsMatch(title) || TypesetMaths.IsFormula(title)
            || ChapterPlanner.IsDivider(title) || ChapterPlanner.IsSkippable(title) || ChapterOpening().IsMatch(title))
        {
            return null;
        }

        var after = NextContentLine(lines, titleLine);
        if (after >= 0 && IsChapterMarker(lines[after].Text))
        {
            return null;
        }

        // The last pair of such a list has no marker after it, but it has the pair before it, one number lower. A
        // marker that counts from the start again after a list is the first chapter behind the contents.
        var before = PreviousContentLine(lines, marker);
        if (before >= 0 && MarkdownSections.HeadingOf(lines[before].Text.Trim()) is not null
            && PreviousContentLine(lines, before) is >= 0 and var earlier && IsChapterMarker(lines[earlier].Text)
            && !(MarkerNumber(lines[earlier].Text) >= MarkerNumber(lines[marker].Text)))
        {
            return null;
        }

        return (titleLine, title);
    }

    private static int? MarkerNumber(string line) =>
        int.TryParse(Digits().Match(line).Value, NumberStyles.None, CultureInfo.InvariantCulture, out var number) ? number : null;

    private static bool IsChapterMarker(string line) =>
        MarkdownSections.HeadingOf(line.Trim()) is { } heading && ChapterMarker().IsMatch(heading.Title);

    private static int PreviousContentLine(List<PagedLine> lines, int before)
    {
        for (var i = before - 1; i >= 0 && i >= before - 4; i--)
        {
            if (!string.IsNullOrWhiteSpace(lines[i].Text))
            {
                return i;
            }
        }

        return -1;
    }

    /// <summary>
    /// A wrapped title continues as a few plain words. A fence, list item, table row, image or quote after a heading
    /// that ends in a colon is what the heading introduces, not the rest of its title.
    /// </summary>
    private static bool ContinuesTitle(string text) =>
        text.Length <= 40
        && !text.Contains(". ", StringComparison.Ordinal)
        && !text.Contains('=', StringComparison.Ordinal)
        && !TypesetMaths.IsFormula(text)
        && !MarkdownFence.IsFenceLine(text)
        && !BlockStart().IsMatch(text);

    private static int NextContentLine(List<PagedLine> lines, int after)
    {
        for (var i = after + 1; i < lines.Count && i <= after + 4; i++)
        {
            if (!string.IsNullOrWhiteSpace(lines[i].Text))
            {
                return i;
            }
        }

        return -1;
    }

    private static List<HeadingInfo> FindHeadings(List<PagedLine> lines)
    {
        var headings = new List<HeadingInfo>();
        var fence = default(MarkdownFence);
        for (var i = 0; i < lines.Count; i++)
        {
            var text = lines[i].Text;
            if (!fence.Read(text) && !fence.IsOpen && MarkdownSections.HeadingOf(text) is { } heading)
            {
                headings.Add(new HeadingInfo(heading.Title, heading.Level, i));
            }
        }

        return headings;
    }

    private static List<HeadingInfo> TopLevelHeadings(List<HeadingInfo> headings)
    {
        if (headings.Count == 0)
        {
            return [];
        }

        var top = headings.Min(h => h.Level);
        return headings.Where(h => h.Level == top).ToList();
    }

    private static bool IsBlank(List<PagedLine> lines, int from, int to)
    {
        for (var i = from; i < to; i++)
        {
            if (!string.IsNullOrWhiteSpace(lines[i].Text))
            {
                return false;
            }
        }

        return true;
    }

    private static bool StartsWithDigit(string title) => title.Length > 0 && char.IsAsciiDigit(title[0]);

    private static PdfChapter Build(int ordinal, string title, List<PagedLine> lines, int from, int to, bool skipIndex, int? headingLine)
    {
        var builder = new StringBuilder();
        var firstPage = 0;
        var lastPage = 0;
        var fence = default(MarkdownFence);
        for (var i = from; i < to; i++)
        {
            var (text, page) = lines[i];
            if (!string.IsNullOrWhiteSpace(text))
            {
                firstPage = firstPage == 0 ? page : firstPage;
                lastPage = page;
            }

            if (!fence.Read(text) && !fence.IsOpen && MarkdownSections.HeadingOf(text) is { } heading)
            {
                text = i == headingLine
                    ? "# " + title
                    : new string('#', Math.Clamp(heading.Level, 2, 6)) + " " + heading.Title;
            }

            builder.Append(text).Append('\n');
        }

        var pages = firstPage == 0 ? "" : firstPage == lastPage
            ? firstPage.ToString(CultureInfo.InvariantCulture)
            : string.Create(CultureInfo.InvariantCulture, $"{firstPage}-{lastPage}");
        return new PdfChapter(ordinal, title, builder.ToString(), skipIndex, pages);
    }

    [GeneratedRegex(@"^(?:[-*+>]\s|\d{1,3}[.)]\s|[|<]|!\[)", RegexOptions.None, BookText.MatchTimeout)]
    private static partial Regex BlockStart();

    [GeneratedRegex(@"^(?<chapter>\d{1,3}|[A-Z])\.\d", RegexOptions.None, BookText.MatchTimeout)]
    private static partial Regex Subsection();

    [GeneratedRegex(@"^(?<lead>\d(?: ?\d)?)(?<gap> ?)(?<rest>\p{Lu}.*)$", RegexOptions.None, BookText.MatchTimeout)]
    private static partial Regex DrawnNumeral();

    // Front matter by its title in an EPUB, where a title is a file of its own; in a PDF every heading is a
    // candidate, and this one is as often a section ("Credits" in a chapter about taxes).
    [GeneratedRegex(@"^credits[.:]?$", RegexOptions.IgnoreCase, BookText.MatchTimeout)]
    private static partial Regex SectionName();

    [GeneratedRegex(@"^\d{1,3}(?:\.\d{1,3})+\.?$", RegexOptions.None, BookText.MatchTimeout)]
    private static partial Regex NumberOnly();

    [GeneratedRegex(@"^(?:(?:chapter|appendix)\s+(?:\d{1,3}|[A-Z])|\d{1,3})$", RegexOptions.IgnoreCase, BookText.MatchTimeout)]
    private static partial Regex ChapterMarker();

    [GeneratedRegex(@"\d+", RegexOptions.None, BookText.MatchTimeout)]
    private static partial Regex Digits();

    [GeneratedRegex(@"^(?<letter>[A-Z])\s+\S", RegexOptions.None, BookText.MatchTimeout)]
    private static partial Regex LetteredAppendix();

    [GeneratedRegex(@"^appendi(?:x|ces|xes)$", RegexOptions.IgnoreCase, BookText.MatchTimeout)]
    private static partial Regex AppendixDivider();

    [GeneratedRegex(@"^appendix\s+(?<letter>[A-Z]|\d{1,2})\b", RegexOptions.IgnoreCase, BookText.MatchTimeout)]
    private static partial Regex Appendix();

    [GeneratedRegex(@"^(?:#{1,6}\s+)?(?:this chapter covers|in this chapter|what this chapter covers|chapter objectives|learning objectives|in this chapter,? (?:you|we))\b", RegexOptions.IgnoreCase, BookText.MatchTimeout)]
    private static partial Regex ChapterOpening();

    [GeneratedRegex("^" + ChapterPlanner.BackMatterName + "(?:" + ChapterPlanner.Joined + ChapterPlanner.BackMatterName + ")*" + ChapterPlanner.TitleEnd, RegexOptions.IgnoreCase, BookText.MatchTimeout)]
    private static partial Regex BackMatter();

    [GeneratedRegex(@"^(?:(?:brief\s+|detailed\s+)?contents|table\s+of\s+contents)$", RegexOptions.IgnoreCase, BookText.MatchTimeout)]
    private static partial Regex ContentsTitle();

    // At least two words before the page number: "Part 3" and "C# 6" are headings, "Survival of the sharpest 3" is an entry.
    [GeneratedRegex(@"^\S+(?:\s+\S+)+\s+\d{1,4}$", RegexOptions.None, BookText.MatchTimeout)]
    private static partial Regex TrailingPageNumber();

    [GeneratedRegex(@"^\d{1,3}$", RegexOptions.None, BookText.MatchTimeout)]
    private static partial Regex BareNumber();

    [GeneratedRegex(@"\.{3,}", RegexOptions.None, BookText.MatchTimeout)]
    private static partial Regex DotLeaders();

    [GeneratedRegex(@"^(?:summary|figure|table|listing|note|tip|warning|exercise|key takeaways|conclusion)\b", RegexOptions.IgnoreCase, BookText.MatchTimeout)]
    private static partial Regex Boilerplate();
}
