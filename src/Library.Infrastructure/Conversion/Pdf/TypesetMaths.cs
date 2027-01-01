using System.Text;
using System.Text.RegularExpressions;

namespace Library.Infrastructure.Conversion.Pdf;

// What a PDF typeset in TeX loses on the way to text. The fonts draw "defined as" as a delta over an equals sign and
// "not equal" as a slash over one, and the text layer holds the two glyphs marker then writes: "∆=", "6=". Formulas
// marker reads from the picture come back with every letter a token of its own ("h r = 1 2"), which TeX would
// typeset the same but nobody can search.
internal static partial class TypesetMaths
{
    private static readonly string[] Operators = ["≜", "∈", "∉", "∧", "∨", "⇒", "□", "◇", "↦", "¬", "∀", "∃", "≡", "∪", "∩", "⊆", "≠", "/\\", "\\/"];

    private static readonly string[] Articles = ["The", "A", "An", "Using", "Use", "With", "Why", "How", "When", "What", "On", "Of", "And"];

    // A line of text outside a displayed formula. Code in backticks is left as it is.
    public static string Repair(string line)
    {
        if (!line.Contains('`', StringComparison.Ordinal))
        {
            return Text(line);
        }

        var builder = new StringBuilder(line.Length);
        var from = 0;
        foreach (Match code in CodeSpan().Matches(line))
        {
            builder.Append(Text(line[from..code.Index])).Append(code.Value);
            from = code.Index + code.Length;
        }

        return builder.Append(Text(line[from..])).ToString();
    }

    // Joins tokens of one letter or digit that stand next to each other. TeX ignores the spaces of a formula, so the
    // formula is the same one; a space behind a command (\in S) is the only one that means something, and a command
    // is never a token of one character.
    public static string Tighten(string formula)
    {
        if (!formula.Contains(' ', StringComparison.Ordinal))
        {
            return formula;
        }

        var tokens = formula.Split(' ');
        var builder = new StringBuilder(formula.Length);
        for (var i = 0; i < tokens.Length; i++)
        {
            if (i > 0 && !(IsSymbol(tokens[i - 1]) && IsSymbol(tokens[i])))
            {
                builder.Append(' ');
            }

            builder.Append(tokens[i]);
        }

        return builder.ToString();

        static bool IsSymbol(string token) => token.Length == 1 && char.IsAsciiLetterOrDigit(token[0]);
    }

    // A line of a specification or a numbered formula that marker took for a heading because it stands alone. One
    // operator in a title does not make it one ("Choosing Between == and is", "1.1 The := Operator"): the line has
    // to have the shape of a definition, a declaration or a formula.
    public static bool IsFormula(string title)
    {
        if (EquationLabel().IsMatch(title))
        {
            return true;
        }

        if (Numbered().IsMatch(title))
        {
            return false;
        }

        // A conjunct or a disjunct of a specification typed in ASCII.
        if (title.StartsWith("/\\ ", StringComparison.Ordinal) || title.StartsWith("\\/ ", StringComparison.Ordinal))
        {
            return true;
        }

        if (IsStatement(title) || Declaration().IsMatch(title))
        {
            return true;
        }

        var definition = Definition().Match(title);
        if (definition.Success && !Articles.Contains(definition.Groups["name"].Value, StringComparer.Ordinal))
        {
            // "≜" and "::=" define whatever stands before them, and so does any sign behind a name no title starts
            // with: "HCini", "x[i]". "=", "==" and ":=" also stand in titles ("REST = Representational State
            // Transfer", "No = Yes"): there words follow, and in a specification an expression does.
            var op = definition.Groups["op"].Value;
            var name = definition.Groups["name"].Value;
            if (op is "≜" or "::=" || IsSpecificationName(name))
            {
                return true;
            }

            if (!IsProse(title[definition.Length..]) && (op == "==" || IsIdentifier(name)))
            {
                return true;
            }
        }

        var operators = Operators.Sum(o => Count(title, o));
        var tokens = title.Split(' ', StringSplitOptions.RemoveEmptyEntries);

        // A conjunct, or a line that goes on from the one above: "∧ let n ≜ Len(q) in q′ = Tail(q)", "in ∧ x′ = x + 1".
        // The keywords are small capitals in print and lower case in the text.
        if (operators > 0 && (title[0] is '∧' or '∨' || Continuations.Contains(tokens[0], StringComparer.Ordinal)) && tokens.Count(token => token.Any(char.IsLetter)) > 1)
        {
            return true;
        }

        // Operators that a title names ("The ∧ and ∨ Operators", "Always (□) and Eventually (◇)") stand among
        // words of a sentence; a formula has none, and the keywords of TLA+ are capitals. A title may also list
        // them behind one word ("Logic: ∧, ∨, ¬, ⇒", "¬ Negation"); a formula has something to operate on.
        var words = tokens.Where(token => token.Any(char.IsLetter)).ToList();
        if (tokens.Any(word => SentenceWords.Contains(word.Trim(',', ':', '(', ')'), StringComparer.Ordinal)) || (words.Count <= 1 && words.All(IsProse)))
        {
            return false;
        }

        return operators >= 2 || (operators == 1 && title[0] is '∧' or '∨' or '¬' or '∀' or '∃' or '□' or '◇');
    }

    private static readonly string[] Continuations = ["in", "let", "if", "then", "else", "unchanged", "choose", "enabled"];

    private static readonly string[] SentenceWords =
        ["and", "or", "the", "The", "of", "for", "For", "to", "an", "An", "in", "In", "with", "With", "vs", "is", "are", "on", "On", "by", "from", "From", "as"];

    // A PlusCal statement, as the books print them: "x := x + 1;", "goto l1;", "skip;", "end while;". Not a sentence
    // that ends with a semicolon: that one starts with a capital.
    private static bool IsStatement(string title) =>
        title.EndsWith(';') && (!title.Contains(' ', StringComparison.Ordinal) || title.AsSpan().ContainsAny(StatementSigns) || !title.Any(char.IsUpper));

    private static readonly System.Buffers.SearchValues<char> StatementSigns = System.Buffers.SearchValues.Create("=:()[]<>+*/\\'\"0123456789");

    // Words and the punctuation of a sentence, with at least one word of three letters that is not all capitals
    // ("TRUE" and "BOOLEAN" are values).
    private static bool IsProse(string text)
    {
        var word = false;
        foreach (var part in text.Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            if (!part.All(c => char.IsLetter(c) || c is '-' or '\'' or '\u2019' or '?' or '!' or '.' or ',' or ':'))
            {
                return false;
            }

            word |= part.Count(char.IsLetter) >= 3 && part.Any(char.IsLower);
        }

        return word;
    }

    // A capital inside a word ("HCini", "TypeInvariant"), or an index, a prime, an underscore or a digit.
    private static bool IsSpecificationName(string name)
    {
        for (var i = 1; i < name.Length; i++)
        {
            if ((char.IsUpper(name[i]) && char.IsLower(name[i - 1])) || (char.IsUpper(name[i]) && char.IsLetter(name[i - 1]) && name.Any(char.IsLower)) || name[i] is '[' or '(' or '\'' or '_' || char.IsDigit(name[i]))
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsIdentifier(string name) =>
        name.Length <= 2 || name.Skip(1).Any(char.IsUpper) || name.Any(c => !char.IsLetter(c));

    private static int Count(string text, string part)
    {
        var count = 0;
        for (var at = text.IndexOf(part, StringComparison.Ordinal); at >= 0; at = text.IndexOf(part, at + part.Length, StringComparison.Ordinal))
        {
            count++;
        }

        return count;
    }

    private static string Text(string text)
    {
        if (text.Contains('∆', StringComparison.Ordinal) || text.Contains('∈', StringComparison.Ordinal))
        {
            text = text.Replace("∆=", "≜", StringComparison.Ordinal).Replace("∈/", "∉", StringComparison.Ordinal);
        }

        if (text.Contains('✷', StringComparison.Ordinal) || text.Contains('✸', StringComparison.Ordinal))
        {
            text = Modal().Replace(text, m => m.Value == "✷" ? "□" : "◇");
        }

        if (text.Contains('=', StringComparison.Ordinal) || text.Contains('→', StringComparison.Ordinal))
        {
            text = Overstruck().Replace(text, m => m.Value[0] == '6' ? "≠" : "↦");
        }

        return text.Contains('$', StringComparison.Ordinal)
            ? Inline().Replace(text, m => "$" + Tighten(m.Groups["body"].Value) + "$")
            : text;
    }

    [GeneratedRegex("`[^`]*`", RegexOptions.None, BookText.MatchTimeout)]
    private static partial Regex CodeSpan();

    // A formula, not a price: nothing but the formula between the two signs, no space inside them, no digit behind
    // the second, and a command, a brace, a script or an equals sign in it.
    [GeneratedRegex(@"(?<![\\$\w])\$(?=[^\s$])(?<body>(?=[^$\n]*[\\{}^_=])[^$\n]*?[^\s$])\$(?![\d$])", RegexOptions.None, BookText.MatchTimeout)]
    private static partial Regex Inline();

    [GeneratedRegex(@"(?<=\s)(?:6=|7→)(?=\s)", RegexOptions.None, BookText.MatchTimeout)]
    private static partial Regex Overstruck();

    // The box and the diamond of temporal logic stand in front of what they apply to; a row of stars is a rating.
    [GeneratedRegex(@"✷(?=[\[(\p{L}¬✸])|✸(?=[\[(\p{L}¬✷])", RegexOptions.None, BookText.MatchTimeout)]
    private static partial Regex Modal();

    [GeneratedRegex(@"^\(\d{1,3}\.\d{1,3}\)\s", RegexOptions.None, BookText.MatchTimeout)]
    private static partial Regex EquationLabel();

    [GeneratedRegex(@"^(?:\d+(?:\.\d+)*\.?|(?:chapter|appendix|part)\s+\S+)(?:\s|$)", RegexOptions.IgnoreCase, BookText.MatchTimeout)]
    private static partial Regex Numbered();

    [GeneratedRegex(@"^(?<name>[^\s=≜:<←]+(?:\s?\([^()]*\))?)\s*(?<op>≜|::=|:=|==|<-|←|=)(?:\s|$)", RegexOptions.None, BookText.MatchTimeout)]
    private static partial Regex Definition();

    // The statements that open a TLA+ module, followed by a name and not by a word ("module HourClock", "variable hr",
    // not "module system"), and the lines of a TLC configuration, as the books print them.
    [GeneratedRegex(@"^(?:(?:module|extends|instance|local\s+instance|assume|theorem|constants?|variables?)\s+(?:[A-Z(]|(?!(?:in|of|no|is|as|at|to|on|or|an|by|if|it|we|be|do|so|up|my|a)(?:\s|$))\S{1,2}(?:\s|$)|[a-z]+[A-Z]|\S+[,;])|(?:SPECIFICATION|INVARIANT|PROPERTY|SYMMETRY|CONSTRAINT|INIT|NEXT|VIEW)\s+[A-Z]\w*[a-z]\w*$|UNCHANGED\s+\S)", RegexOptions.None, BookText.MatchTimeout)]
    private static partial Regex Declaration();
}
