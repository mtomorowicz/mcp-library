using System.Text;
using System.Text.RegularExpressions;

namespace Library.Infrastructure.Conversion.Pdf;

/// <summary>
/// What a PDF typeset in TeX loses on the way to text. The fonts draw "not equal" as a slash over an equals sign
/// and "defined as" as a delta over one, and the text layer holds the two glyphs marker then writes: "6=", "∆=".
/// Formulas marker reads from the picture come back with every letter a token of its own ("h r = 1 2"), which
/// TeX would typeset the same but nobody can search.
/// </summary>
internal static partial class TypesetMaths
{
    private static readonly (string Written, string Meant)[] Glyphs =
    [
        ("∆=", "≜"),
        ("∈/", "∉"),
        ("✷", "□"),
        ("✸", "◇"),
    ];

    private static readonly string[] Operators =
        ["≜", "==", "::=", ":=", "<-", "←", "∈", "∉", "∧", "∨", "⇒", "□", "◇", "↦", "/\\", "\\/", " = "];

    /// <param name="display">Whether the line starts inside a <c>$$</c> formula; updated to how it ends.</param>
    public static string Repair(string line, ref bool display)
    {
        if (!line.Contains('$', StringComparison.Ordinal))
        {
            return display ? Tighten(line) : Symbols(line);
        }

        var parts = line.Split("$$");
        for (var i = 0; i < parts.Length; i++)
        {
            parts[i] = display
                ? Tighten(parts[i])
                : Inline().Replace(Symbols(parts[i]), m => "$" + Tighten(m.Groups["body"].Value) + "$");
            display = i < parts.Length - 1 ? !display : display;
        }

        return string.Join("$$", parts);
    }

    /// <summary>A line of a specification or a numbered formula that marker took for a heading because it stands alone.</summary>
    public static bool IsFormula(string title) =>
        Operators.Any(o => title.Contains(o, StringComparison.Ordinal))
        || EquationLabel().IsMatch(title)
        || Declaration().IsMatch(title);

    private static string Symbols(string text)
    {
        foreach (var (written, meant) in Glyphs)
        {
            text = text.Replace(written, meant, StringComparison.Ordinal);
        }

        return text.Contains('=', StringComparison.Ordinal) || text.Contains('→', StringComparison.Ordinal)
            ? Overstruck().Replace(text, m => m.Value[0] == '6' ? "≠" : "↦")
            : text;
    }

    /// <summary>
    /// Joins tokens of one letter or digit that stand next to each other. TeX ignores the spaces of a formula, so
    /// the formula is the same one; a space behind a command (<c>\in S</c>) is the only one that means something,
    /// and a command is never a token of one character.
    /// </summary>
    private static string Tighten(string formula)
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

    // A formula, not a price: it holds a command, a brace, a script or an equals sign.
    [GeneratedRegex(@"(?<!\\)\$(?<body>(?=[^$\n]*[\\{}^_=])[^$\n]+?)(?<!\\)\$")]
    private static partial Regex Inline();

    [GeneratedRegex(@"(?<=\s)(?:6=|7→)(?=\s)")]
    private static partial Regex Overstruck();

    [GeneratedRegex(@"^\(\d{1,3}\.\d{1,3}\)\s")]
    private static partial Regex EquationLabel();

    // The statements that open a TLA+ module and the lines of a TLC configuration, as the books print them.
    [GeneratedRegex(@"^(?:(?:module|extends|variables?|constants?|instance|local|assume|theorem)\s+\S|(?:SPECIFICATION|INVARIANT|PROPERTY|SYMMETRY|CONSTRAINT|INIT|NEXT|VIEW)\s+[A-Z]\w*[a-z]\w*$)")]
    private static partial Regex Declaration();
}
