using System.Text;

namespace Library.Core.Search;

/// <summary>
/// What of a query goes to full-text search. The websearch syntax reads every minus in front of a word as "without
/// this word", which suits a sentence and not what people ask about code: <c>x - 1</c> would exclude every passage
/// with a 1, <c>Len(s)-1</c> likewise, and <c>-deadlock</c> alone would match the whole shelf except the passages
/// about the flag. A letter that stands alone inside notation (<c>x'</c>, <c>[]&lt;&gt;P</c>, <c>&lt;&lt;a,b&gt;&gt;</c>,
/// <c>f(x)</c>) is left out: the signs are not indexed, and the lone letter matches wherever a variable has that
/// name. A word that is written with a sign inside it (<c>k-means</c>, <c>A/B</c>, <c>I/O</c>, <c>v1.2.3</c>) is one
/// word and goes as it is. The order of the query is kept, because <c>OR</c> binds what stands beside it.
/// </summary>
public static class LexicalQuery
{
    // The partial-match form of the query pairs every term with every other one, and PostgreSQL refuses a query
    // that grows too big. Counted as PostgreSQL counts: "a,b,c" is three.
    public const int MaxWords = 40;

    private const int MaxWordLength = 200;

    // Forty words of two hundred letters; whatever a query holds beyond that was never going to be looked up.
    private const int MaxLength = 8000;

    private static readonly char[] SentenceEnd = ['?', '.', ',', ':', ';', '!'];

    // Signs a word may hold inside it: "k-means", "A/B", "don't", "C++17", "a_b", "x@y.z".
    private static readonly char[] Joiners = ['-', '/', '.', '\'', '\u2019', '+', '&', '_', '#', '@'];

    // Signs of ordinary writing, which say nothing about the word beside them being code.
    private const string Writing = ",;:!?%$\u20ac\u00a3\u00b0\"\u201c\u201d\u2018\u00ab\u00bb\u2026";

    private const string Brackets = "()[]{}";

    /// <returns>The text to parse with the websearch syntax, or null when the query has no word to look up.</returns>
    public static string? Prepare(string query)
    {
        query = query.Length > MaxLength ? query[..MaxLength] : query;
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

                // A phrase of several words goes as it is written: inside quotes nothing is an operator, and the
                // words are matched in their order, so a lone letter does no harm there. One word in quotes is a
                // word like any other: "[]<>P" would be every P on the shelf.
                var quoted = query[(open + 1)..close].Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
                var phrase = quoted.Length == 1
                    ? Clean(quoted[0], code: false)
                    : string.Join(' ', quoted.Select(word => WithoutLongRuns(word).TrimStart('-')).Where(word => word.Any(char.IsLetterOrDigit)));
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

    /// <summary>
    /// A token of signs alone, other than the dash and the bullet of ordinary writing: "=", "->", "/\", "[]". Or a
    /// minus between two single letters or digits: "x - 1", "n - 1".
    /// </summary>
    private static bool LooksLikeCode(string query)
    {
        var tokens = query.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        for (var i = 0; i < tokens.Length; i++)
        {
            var token = tokens[i];
            if (!token.Any(char.IsLetterOrDigit) && token.Any(c => c is not ('-' or '–' or '—' or ':' or '&' or '|' or '•' or '·' or ',' or '.' or ';' or '!' or '?' or '"')))
            {
                return true;
            }

            if (token == "-" && i > 0 && i + 1 < tokens.Length && IsOneLetter(tokens[i - 1]) && IsOneLetter(tokens[i + 1]))
            {
                return true;
            }
        }

        return false;

        // Not the words of one letter: "Plan B - a guide", "R - A Language".
        static bool IsOneLetter(string token) => token.Length == 1 && char.IsLetterOrDigit(token[0]) && !IsCaseless(token[0]) && token[0] is not ('a' or 'A' or 'I');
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
            return name.Length <= MaxWordLength ? name : "";
        }

        // The token is read as the words in it: what stands between signs that no word holds. "(k-means)" is one
        // word, "Len(s)-1" is three, and "<<a,b>>" two. A minus in front of such a word is dropped with the other
        // signs: after a bracket the websearch syntax would read it as "without the next word".
        code = code || HasNotation(token);
        var words = new List<string>();
        var start = 0;
        while (start < token.Length)
        {
            if (!IsWordCharacter(token[start]))
            {
                start++;
                continue;
            }

            var end = start;
            while (end < token.Length && IsWordCharacter(token[end]))
            {
                end++;
            }

            AddWords(token[start..end], code, words);
            start = end;
        }

        return string.Join(' ', words);
    }

    private static void AddWords(string segment, bool code, List<string> words)
    {
        // What stands in front of the word stays (".NET") unless a minus is part of it ("--rm", "(-deadlock)").
        var lead = segment[..(segment.Length - segment.TrimStart(Joiners).Length)];
        var flag = lead.Contains('-');
        segment = segment[lead.Length..];
        var word = segment.TrimEnd(Joiners);
        if (word.Length == 0)
        {
            return;
        }

        if (word.Length == 1)
        {
            if (segment.StartsWith(word + "#", StringComparison.Ordinal) || segment.StartsWith(word + "++", StringComparison.Ordinal))
            {
                words.Add(word + (segment[1] == '#' ? "#" : "++"));
            }
            else if (!flag && Stands(word, code))
            {
                words.Add(word);
            }

            return;
        }

        lead = flag ? "" : lead;

        // One word when single signs join its parts ("k-means", "v1.2.3", "C++17"). Beside notation, parts of one
        // letter each are arithmetic and not a word: "i+1", "x-1".
        var parts = new List<string>();
        var whole = true;
        var letters = true;
        for (var i = 0; i < word.Length;)
        {
            var end = i;
            var isPart = char.IsLetterOrDigit(word[i]);
            while (end < word.Length && char.IsLetterOrDigit(word[end]) == isPart)
            {
                end++;
            }

            var run = word[i..end];
            if (!isPart)
            {
                whole &= run.Length == 1 || run == "++";
            }
            else if (run.Length > MaxWordLength)
            {
                whole = false;
                letters = false;
            }
            else
            {
                parts.Add(run);
                letters &= run.Length == 1 && !IsCaseless(run[0]);
            }

            i = end;
        }

        if (letters)
        {
            // "A/B" and "3-1" are words, and "1..N" goes as it is written: its parts are found side by side and
            // not wherever a 1 stands. Beside notation all of them are arithmetic.
            if (!code)
            {
                words.Add(lead + word);
            }
        }
        else if (whole)
        {
            words.Add(lead + word);
        }
        else
        {
            words.AddRange(parts.Where(part => part.Length > 1 || Stands(part, code)));
        }
    }

    // A letter or digit alone: a capital or a digit outside notation ("Figure 3", "Vitamin C"), a script without case.
    private static bool Stands(string letter, bool code) => IsCaseless(letter[0]) || (!code && !char.IsLower(letter[0]));

    private static bool IsWordCharacter(char c) => char.IsLetterOrDigit(c) || Array.IndexOf(Joiners, c) >= 0;

    /// <summary>A sign that neither a word nor ordinary writing holds, or a bracket inside the token: "f(x)", "x'=1", "[]&lt;&gt;P".</summary>
    private static bool HasNotation(string token)
    {
        var first = token.AsSpan().IndexOfAnyExcept(token.Where(c => !char.IsLetterOrDigit(c)).Distinct().ToArray());
        var last = -1;
        for (var i = token.Length - 1; i >= 0 && last < 0; i--)
        {
            last = char.IsLetterOrDigit(token[i]) ? i : -1;
        }

        for (var i = 0; i < token.Length; i++)
        {
            var c = token[i];
            if (IsWordCharacter(c) || Writing.Contains(c))
            {
                continue;
            }

            if (!Brackets.Contains(c) || (i > first && i < last))
            {
                return true;
            }
        }

        return false;
    }

    private static string WithoutLongRuns(string word)
    {
        if (word.Length <= MaxWordLength)
        {
            return word;
        }

        var text = new StringBuilder(word.Length);
        for (var start = 0; start < word.Length;)
        {
            var end = start;
            while (end < word.Length && char.IsLetterOrDigit(word[end]) == char.IsLetterOrDigit(word[start]))
            {
                end++;
            }

            if (end - start <= MaxWordLength || !char.IsLetterOrDigit(word[start]))
            {
                text.Append(word, start, end - start);
            }

            start = end;
        }

        return text.ToString();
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
