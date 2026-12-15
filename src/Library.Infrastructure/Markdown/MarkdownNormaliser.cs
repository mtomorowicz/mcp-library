using System.Text;
using System.Text.RegularExpressions;

namespace Library.Infrastructure.Markdown;

/// <summary>Cleans converter output without touching the inside of fenced code blocks.</summary>
public static partial class MarkdownNormaliser
{
    public static string Normalise(string markdown)
    {
        var lines = markdown.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');
        var output = new List<string>(lines.Length);
        var inFence = false;
        var blankRun = 0;

        foreach (var raw in lines)
        {
            var line = raw;
            if (Fence().IsMatch(line))
            {
                inFence = !inFence;
                output.Add(line.TrimEnd());
                blankRun = 0;
                continue;
            }

            if (inFence)
            {
                output.Add(line.TrimEnd());
                continue;
            }

            line = line.Replace(' ', ' ').TrimEnd();
            // pandoc renders an empty <br> line as a lone backslash; it carries nothing.
            if (line == "\\")
            {
                line = "";
            }

            if (EmptyHeading().IsMatch(line))
            {
                continue;
            }

            if (line.Length == 0)
            {
                blankRun++;
                if (blankRun > 1)
                {
                    continue;
                }
            }
            else
            {
                blankRun = 0;
            }

            output.Add(line);
        }

        var text = string.Join('\n', output).Trim('\n');
        return text.Length == 0 ? text : text + "\n";
    }

    /// <summary>Prepends a level-one heading when the chapter has none, so every heading tree has a root.</summary>
    public static string EnsureTitleHeading(string markdown, string title)
    {
        if (Heading1().IsMatch(markdown))
        {
            return markdown;
        }

        var builder = new StringBuilder();
        builder.Append("# ").Append(title.Trim()).Append("\n\n").Append(markdown);
        return builder.ToString();
    }

    [GeneratedRegex(@"^\s{0,3}(```|~~~)")]
    private static partial Regex Fence();

    [GeneratedRegex(@"^#{1,6}\s*$")]
    private static partial Regex EmptyHeading();

    [GeneratedRegex(@"^# \S", RegexOptions.Multiline)]
    private static partial Regex Heading1();
}
