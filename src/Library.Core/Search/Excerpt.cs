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
        var span = budget - lead;
        var best = -1;
        var bestScore = Score(matches, 0, maxChars - Ellipsis.Length);
        for (var i = 0; i < matches.Count; i++)
        {
            var score = Score(matches, matches[i].At, matches[i].At + span);
            if (score > bestScore)
            {
                (best, bestScore) = (i, score);
            }
        }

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

        var rest = text[start..];
        var body = rest.Length <= budget ? rest : CutEnd(rest, budget) + Ellipsis;
        // A window that begins inside a code block would be read as prose, and the prose after it as code.
        var fence = OpenFence(text, start);
        return Ellipsis + (fence is null ? " " : "\n" + fence + "\n") + body;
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

    // Different words of the query count before repetitions of one.
    private static int Score(List<(int At, int Term)> matches, int from, int to)
    {
        var inside = matches.Where(m => m.At >= from && m.At < to).ToList();
        return (inside.Select(m => m.Term).Distinct().Count() * 1_000) + Math.Min(inside.Count, 999);
    }

    private static string? OpenFence(string text, int before)
    {
        string? open = null;
        foreach (var line in text[..before].Split('\n'))
        {
            var trimmed = line.TrimStart();
            if (trimmed.StartsWith("```", StringComparison.Ordinal) || trimmed.StartsWith("~~~", StringComparison.Ordinal))
            {
                open = open is null ? trimmed[..3] : null;
            }
        }

        return open;
    }
}
