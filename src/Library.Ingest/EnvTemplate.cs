using System.Text.RegularExpressions;

namespace Library.Ingest;

/// <summary>The lines of an <c>example.env</c>. Setting a value keeps its place and its comment, also where the setting itself is commented out.</summary>
internal sealed partial class EnvTemplate(string text)
{
    /// <summary>Stands in the example for a secret that every installation needs for itself.</summary>
    private const string Placeholder = "change-me";

    private readonly string[] lines = text.ReplaceLineEndings("\n").Split('\n');

    public IReadOnlyList<string> Placeholders => lines
        .Select(l => Setting().Match(l))
        .Where(m => m.Success && !m.Groups["off"].Success && m.Groups["value"].Value.StartsWith(Placeholder, StringComparison.Ordinal))
        .Select(m => m.Groups["key"].Value)
        .ToList();

    /// <returns>False when the example does not know the setting.</returns>
    public bool TrySet(string key, string value)
    {
        var matches = lines.Select((l, i) => (Match: Setting().Match(l), Index: i)).Where(m => m.Match.Success && m.Match.Groups["key"].Value == key).ToList();
        if (matches.Count == 0)
        {
            return false;
        }

        var target = matches.Find(m => !m.Match.Groups["off"].Success);
        lines[target.Match is null ? matches[0].Index : target.Index] = $"{key}={value}";
        return true;
    }

    public override string ToString() => string.Join('\n', lines);

    [GeneratedRegex(@"^(?<off>#\s?)?(?<key>[A-Za-z_][A-Za-z0-9_]*)=(?<value>.*)$")]
    private static partial Regex Setting();
}
