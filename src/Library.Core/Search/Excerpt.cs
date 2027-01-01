using Library.Core.Chunking;

namespace Library.Core.Search;

public static class Excerpt
{
    public const string Ellipsis = "…";

    private const int MaxTerms = 12;

    // Short enough that "embeddings" in a query finds "embedding" and "embedded" in the text.
    private const int StemLength = 6;

    private static readonly HashSet<string> Common = new(StringComparer.OrdinalIgnoreCase)
    {
        "the", "and", "for", "with", "what", "how", "does", "are", "that", "this", "from", "into", "use", "using", "can", "you", "why",
        "when", "which", "where", "who", "was", "were", "has", "have", "not", "but", "its", "their", "than", "then", "between", "about",
    };

    /// <summary>Cuts at a whitespace boundary so a hit never ends mid-word; the cut never goes below 60 % of the budget.</summary>
    public static string Of(string content, int maxChars)
    {
        ArgumentNullException.ThrowIfNull(content);
        ArgumentOutOfRangeException.ThrowIfLessThan(maxChars, 10);
        var text = content.Trim();
        return text.Length <= maxChars ? text : CutEnd(text, maxChars - Ellipsis.Length) + Ellipsis;
    }

    /// <summary>
    /// The part of the text where the words of the query stand closest together, cut at line or word boundaries.
    /// The start of the text is kept when it holds as many of them: a passage reads best from its beginning.
    /// </summary>
    public static string Around(string content, string query, int maxChars)
    {
        ArgumentNullException.ThrowIfNull(content);
        ArgumentNullException.ThrowIfNull(query);
        ArgumentOutOfRangeException.ThrowIfLessThan(maxChars, 10);
        var text = content.Trim();
        if (text.Length <= maxChars)
        {
            return text;
        }

        var matches = Matches(text, Terms(query));
        var budget = maxChars - (2 * Ellipsis.Length);
        var lead = budget / 5;
        var best = BestWindow(matches, budget - lead, Score(matches, maxChars - Ellipsis.Length));
        if (best < 0)
        {
            return Of(text, maxChars);
        }

        var first = matches[best].At;
        var start = Math.Max(0, Math.Min(first - lead, text.Length - budget));
        var line = text.LastIndexOf('\n', first);
        if (line >= start)
        {
            start = line + 1;
        }
        else if (start > 0 && text.IndexOfAny([' ', '\t'], start, first - start) is >= 0 and var space)
        {
            start = space + 1;
        }

        if (start == 0)
        {
            return Of(text, maxChars);
        }

        // What stands in front decides how the first line is read: a window that begins inside a code block or a
        // displayed formula would be read as prose and the prose after it as code or maths, and a heading, a list
        // item or a table row is one only at the start of a line.
        var atLineStart = text[start - 1] == '\n';
        var (fence, maths) = OpenBlock(text, atLineStart ? start : text.LastIndexOf('\n', start) + 1);
        var prefix = Ellipsis + (fence is not null ? "\n" + fence + "\n" : maths ? "\n$$\n" : atLineStart ? "\n" : " ");
        var room = maxChars - prefix.Length;
        if (room <= Ellipsis.Length)
        {
            return Of(text, maxChars);
        }

        var rest = text[start..];
        return prefix + (rest.Length <= room ? rest : CutEnd(rest, room - Ellipsis.Length) + Ellipsis);
    }

    private static string CutEnd(string text, int limit)
    {
        var cut = text.LastIndexOfAny([' ', '\n', '\t'], limit);
        if (cut < limit * 6 / 10)
        {
            cut = limit;
        }

        return text[..cut].TrimEnd();
    }

    private static List<string> Terms(string query)
    {
        var terms = new List<string>();
        var start = -1;
        // A pasted page as a query has its words in the first lines as well as anywhere.
        var end = Math.Min(query.Length, 2_000);
        for (var i = 0; i <= end && terms.Count < MaxTerms; i++)
        {
            if (i < end && char.IsLetterOrDigit(query[i]))
            {
                start = start < 0 ? i : start;
                continue;
            }

            if (start >= 0 && i - start >= 3)
            {
                var word = query[start..i];
                var stem = word.Length > StemLength ? word[..StemLength] : word;
                if (!Common.Contains(word) && !terms.Contains(stem, StringComparer.OrdinalIgnoreCase))
                {
                    terms.Add(stem);
                }
            }

            start = -1;
        }

        return terms;
    }

    private static List<(int At, int Term)> Matches(string text, List<string> terms)
    {
        var matches = new List<(int At, int Term)>();
        for (var t = 0; t < terms.Count; t++)
        {
            for (var at = text.IndexOf(terms[t], StringComparison.OrdinalIgnoreCase); at >= 0; at = text.IndexOf(terms[t], at + 1, StringComparison.OrdinalIgnoreCase))
            {
                if (at == 0 || !char.IsLetterOrDigit(text[at - 1]))
                {
                    matches.Add((at, t));
                }
            }
        }

        matches.Sort();
        return matches;
    }

    /// <summary>The match whose window of <paramref name="span"/> characters scores above <paramref name="toBeat"/> and highest; -1 when none does.</summary>
    private static int BestWindow(List<(int At, int Term)> matches, int span, int toBeat)
    {
        var best = -1;
        var counts = new int[MaxTerms];
        var distinct = 0;
        var end = 0;
        for (var i = 0; i < matches.Count; i++)
        {
            for (; end < matches.Count && matches[end].At < matches[i].At + span; end++)
            {
                distinct += counts[matches[end].Term]++ == 0 ? 1 : 0;
            }

            var score = Score(distinct, end - i);
            if (score > toBeat)
            {
                (best, toBeat) = (i, score);
            }

            distinct -= --counts[matches[i].Term] == 0 ? 1 : 0;
        }

        return best;
    }

    private static int Score(List<(int At, int Term)> matches, int before)
    {
        var seen = new bool[MaxTerms];
        var (distinct, count) = (0, 0);
        foreach (var match in matches.TakeWhile(m => m.At < before))
        {
            count++;
            if (!seen[match.Term])
            {
                seen[match.Term] = true;
                distinct++;
            }
        }

        return Score(distinct, count);
    }

    // Different words of the query count before repetitions of one.
    private static int Score(int distinct, int count) => (distinct * 1_000) + Math.Min(count, 999);

    /// <summary>The code fence that is open at the line starting at <paramref name="lineStart"/>, or whether a displayed formula is.</summary>
    private static (string? Fence, bool Maths) OpenBlock(string text, int lineStart)
    {
        var fence = default(MarkdownFence);
        var maths = false;
        foreach (var line in text[..lineStart].Split('\n'))
        {
            if (fence.Read(line) || fence.IsOpen)
            {
                continue;
            }

            // "$$" on a line of its own, or in front of the first line of the formula; "$$ x $$" on one line opens nothing.
            var marks = 0;
            for (var at = line.IndexOf("$$", StringComparison.Ordinal); at >= 0; at = line.IndexOf("$$", at + 2, StringComparison.Ordinal))
            {
                marks++;
            }

            maths ^= marks % 2 == 1;
        }

        return (fence.Opener, maths);
    }
}
