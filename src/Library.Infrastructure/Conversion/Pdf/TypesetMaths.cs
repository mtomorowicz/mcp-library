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

        if (title.EndsWith(';') || Declaration().IsMatch(title))
        {
            return true;
        }

        var definition = Definition().Match(title);
        if (definition.Success && !Articles.Contains(definition.Groups["name"].Value, StringComparer.Ordinal))
        {
            // "≜" and "::=" define whatever stands before them; "=" and "==" also stand in prose, where the word
            // before them is a word and not "HCini", "x[i]" or "p".
            if (definition.Groups["op"].Value is "≜" or "::=" || IsIdentifier(definition.Groups["name"].Value))
            {
                return true;
            }
        }

        var operators = Operators.Sum(o => Count(title, o));
        return operators >= 2 || (operators == 1 && title[0] is '∧' or '∨' or '¬' or '∀' or '∃' or '□' or '◇');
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
    [GeneratedRegex(@"^(?:(?:module|extends|instance|local\s+instance|assume|theorem|constants?|variables?)\s+(?:[A-Z(]|\S{1,2}(?:\s|$)|[a-z]+[A-Z]|\S+[,;])|(?:SPECIFICATION|INVARIANT|PROPERTY|SYMMETRY|CONSTRAINT|INIT|NEXT|VIEW)\s+[A-Z]\w*[a-z]\w*$)", RegexOptions.None, BookText.MatchTimeout)]
    private static partial Regex Declaration();
}
