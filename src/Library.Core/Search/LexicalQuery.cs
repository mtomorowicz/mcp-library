namespace Library.Core.Search;

/// <summary>
/// What of a query goes to full-text search. The websearch syntax reads every minus in front of a word as "without
/// this word", which suits a sentence and not what people ask about code: <c>x - 1</c> would exclude every passage
/// with a 1, and <c>-deadlock</c> alone would match the whole shelf except the passages about the flag. A token
/// that is one letter inside punctuation (<c>x'</c>, <c>[]&lt;&gt;P</c>, <c>&lt;&lt;a,</c>) is left out: the
/// punctuation is not indexed, and the lone letter matches wherever a variable has that name.
/// </summary>
public static class LexicalQuery
{
    // The partial-match form of the query pairs every term with every other one.
    public const int MaxWords = 40;

    /// <returns>The text to parse with the websearch syntax, or null when the query has no word to look up.</returns>
    public static string? Prepare(string query)
    {
        var kept = new List<string>();
        var excluded = new List<string>();
        var quoted = false;
        foreach (var token in query.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))
        {
            var insideQuotes = quoted;
            quoted ^= token.Count(c => c == '"') % 2 == 1;
            if (insideQuotes || token[0] == '"')
            {
                kept.Add(token);
            }
            else if (token[0] != '-')
            {
                if (IsWord(token))
                {
                    kept.Add(token);
                }
            }
            else if (token.Length > 1 && (token[1] == '"' || (char.IsLetterOrDigit(token[1]) && token.Count(char.IsLetterOrDigit) > 1)))
            {
                excluded.Add(token);
            }
            else if (token.TrimStart('-') is { Length: > 0 } bare && IsWord(bare))
            {
                // "--rm", "->", "-d": a minus that is part of what is written, not a wish to exclude.
                kept.Add(bare);
            }
        }

        if (kept.Count == 0)
        {
            // Nothing is asked for but "not this": the word itself is what is meant.
            kept.AddRange(excluded.Select(e => e[1..]).Where(IsWord));
            excluded.Clear();
        }

        return kept.Count == 0 ? null : string.Join(' ', kept.Take(MaxWords).Concat(excluded.Take(MaxWords)));
    }

    /// <summary>Quotes, an exclusion or an OR mean the caller is being precise; partial matches would only add noise.</summary>
    public static bool UsesOperators(string prepared) =>
        prepared.Contains('"') || prepared.StartsWith('-') || prepared.Contains(" -", StringComparison.Ordinal) || prepared.Contains(" OR ", StringComparison.Ordinal);

    private static bool IsWord(string token)
    {
        var letters = token.Count(char.IsLetterOrDigit);
        if (letters != 1)
        {
            return letters > 1;
        }

        // One letter on its own is a name when it is a capital or a digit ("C", "C#", "Python 3"); inside other
        // punctuation, or in lower case, it is a variable or an article.
        var bare = token.TrimEnd('#', '+', '?', '.', ',', ':', ';', '!');
        return bare.Length == 1 && (char.IsUpper(bare[0]) || char.IsDigit(bare[0]));
    }
}
