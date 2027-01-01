using System.Text;

namespace Library.Core.Search;

/// <summary>
/// What of a query goes to full-text search. The websearch syntax reads every minus in front of a word as "without
/// this word", which suits a sentence and not what people ask about code: <c>x - 1</c> would exclude every passage
/// with a 1, <c>Len(s)-1</c> likewise, and <c>-deadlock</c> alone would match the whole shelf except the passages
/// about the flag. A letter that stands alone inside punctuation (<c>x'</c>, <c>[]&lt;&gt;P</c>, <c>&lt;&lt;a,b&gt;&gt;</c>)
/// is left out: the punctuation is not indexed, and the lone letter matches wherever a variable has that name.
/// The order of the query is kept, because <c>OR</c> binds what stands beside it.
/// </summary>
public static class LexicalQuery
{
    // The partial-match form of the query pairs every term with every other one, and PostgreSQL refuses a query
    // that grows too big. Counted as PostgreSQL counts: "a,b,c" is three.
    public const int MaxWords = 40;

    private const int MaxWordLength = 200;

    private static readonly char[] SentenceEnd = ['?', '.', ',', ':', ';', '!'];

    /// <returns>The text to parse with the websearch syntax, or null when the query has no word to look up.</returns>
    public static string? Prepare(string query)
    {
        var code = LooksLikeCode(query);
        var items = new List<(string Text, bool Excluded)>();
        var i = 0;
        while (i < query.Length)
        {
            if (char.IsWhiteSpace(query[i]))
            {
                i++;
                continue;
            }

            var excluded = query[i] == '-' && i + 1 < query.Length && query[i + 1] == '"' && (i == 0 || char.IsWhiteSpace(query[i - 1]));
            if (query[i] == '"' || excluded)
            {
                var open = excluded ? i + 1 : i;
                var close = query.IndexOf('"', open + 1);
                if (close < 0)
                {
                    // A quote that is never closed is punctuation.
                    i = open + 1;
                    continue;
                }

                var phrase = string.Join(' ', query[(open + 1)..close]
                    .Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)
                    .Select(word => Clean(word, code: false))
                    .Where(word => word.Length > 0));
                if (phrase.Length > 0)
                {
                    items.Add(('"' + phrase + '"', excluded));
                }

                i = close + 1;
                continue;
            }

            var end = i;
            while (end < query.Length && !char.IsWhiteSpace(query[end]) && query[end] != '"')
            {
                end++;
            }

            var token = query[i..end];
            i = end;

            // "-word" is an exclusion directly in front of a word of two letters or more; "--rm", "->", "-d" are
            // a minus that is part of what is written.
            if (token.Length > 2 && token[0] == '-' && char.IsLetterOrDigit(token[1]) && Clean(token[1..], code) is { Length: > 1 } unwanted && char.IsLetterOrDigit(unwanted[0]))
            {
                items.Add((unwanted.Split(' ')[0], true));
            }
            else if (Clean(token, code) is { Length: > 0 } wanted)
            {
                items.Add((wanted, false));
            }
        }

        if (!items.Exists(item => !item.Excluded))
        {
            // Nothing is asked for but "not this": the word itself is what is meant.
            items = items.ConvertAll(item => (item.Text, false));
        }

        var budget = MaxWords;
        var parts = new List<string>();
        foreach (var (text, excluded) in items)
        {
            if (budget == 0)
            {
                break;
            }

            parts.Add((excluded ? "-" : "") + FirstWords(text, ref budget));
        }

        return parts.Count == 0 ? null : string.Join(' ', parts);
    }

    /// <summary>Quotes, an exclusion or an OR mean the caller is being precise; partial matches would only add noise.</summary>
    public static bool UsesOperators(string prepared) =>
        prepared.Contains('"') || prepared.StartsWith('-') || prepared.Contains(" -", StringComparison.Ordinal) || prepared.Contains(" OR ", StringComparison.Ordinal);

    /// <summary>A token of signs alone, other than the dash and the bullet of ordinary writing: "=", "->", "/\", "[]".</summary>
    private static bool LooksLikeCode(string query)
    {
        foreach (var token in query.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))
        {
            if (!token.Any(char.IsLetterOrDigit) && token.Any(c => c is not ('-' or '–' or '—' or ':' or '&' or '|' or '•' or '·' or ',' or '.' or ';' or '!' or '?' or '"')))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>The part of a token that full-text search should see; empty when there is none.</summary>
    private static string Clean(string token, bool code)
    {
        var name = token.TrimEnd(SentenceEnd);
        var letter = name.TrimEnd('#', '+');
        if (letter.Length == 1 && char.IsLetterOrDigit(letter[0]))
        {
            // One letter on its own is a name when something marks it as one: "C#", "c++", a capital or a digit
            // ("C", "Python 3"), a script without case. Beside code, a capital or a digit is a variable or a value.
            var named = name.Length > 1 || IsCaseless(letter[0]) || (!code && !char.IsLower(letter[0]));
            return named ? name : "";
        }

        if (IsNumber(name))
        {
            return name;
        }

        // First the letters that stand alone, then the minus signs: "e-mail" without its "e" must not become "-mail".
        var text = new StringBuilder(token);
        for (var start = 0; start < token.Length; start++)
        {
            if (!char.IsLetterOrDigit(token[start]))
            {
                continue;
            }

            var end = start;
            while (end + 1 < token.Length && char.IsLetterOrDigit(token[end + 1]))
            {
                end++;
            }

            var length = end - start + 1;
            if ((length == 1 && !IsCaseless(token[start])) || length > MaxWordLength)
            {
                text.Replace(token.Substring(start, length), new string(' ', length), start, length);
            }

            start = end;
        }

        for (var i = 0; i < text.Length; i++)
        {
            // After a bracket or another sign the websearch syntax would read "without the next word".
            if (text[i] == '-' && (i == 0 || !char.IsLetterOrDigit(text[i - 1])))
            {
                text[i] = ' ';
            }
        }

        var cleaned = string.Join(' ', text.ToString().Split(' ', StringSplitOptions.RemoveEmptyEntries));
        return cleaned.Any(char.IsLetterOrDigit) ? cleaned : "";
    }

    private static bool IsCaseless(char c) => char.IsLetter(c) && !char.IsUpper(c) && !char.IsLower(c);

    /// <summary>"3.5", "1,000": the parts of a number are not letters standing alone.</summary>
    private static bool IsNumber(string text)
    {
        if (text.Length == 0 || !char.IsDigit(text[0]) || !char.IsDigit(text[^1]))
        {
            return false;
        }

        return text.All(c => char.IsDigit(c) || c is '.' or ',');
    }

    private static string FirstWords(string text, ref int budget)
    {
        for (var i = 0; i < text.Length; i++)
        {
            if (!char.IsLetterOrDigit(text[i]) || (i > 0 && char.IsLetterOrDigit(text[i - 1])))
            {
                continue;
            }

            if (budget == 0)
            {
                var cut = i;
                while (cut > 0 && !char.IsLetterOrDigit(text[cut - 1]))
                {
                    cut--;
                }

                return text[0] == '"' ? text[..cut] + '"' : text[..cut];
            }

            budget--;
        }

        return text;
    }
}
