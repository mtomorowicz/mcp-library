using System.Text;
using System.Text.RegularExpressions;
using Library.Infrastructure.Conversion;
using Library.Core.Chunking;

namespace Library.Infrastructure.Markdown;

/// <summary>Cleans converter output without touching the inside of fenced code blocks.</summary>
public static partial class MarkdownNormaliser
{
    public static string Normalise(string markdown)
    {
        var lines = markdown.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');
        var output = new List<string>(lines.Length);
        var fence = default(MarkdownFence);
        var blankRun = 0;

        foreach (var raw in lines)
        {
            var line = raw;
            if (fence.Read(line))
            {
                output.Add(fence.IsOpen ? CleanFenceOpener(line.TrimEnd()) : line.TrimEnd());
                blankRun = 0;
                continue;
            }

            if (fence.IsOpen)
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

    /// <summary>
    /// Gives the chapter a level-one heading when it has none, so every heading tree has a root. A chapter that
    /// opens with its own title at a deeper level has that heading raised; a second copy above it would repeat
    /// the title in every heading path.
    /// </summary>
    public static string EnsureTitleHeading(string markdown, string title)
    {
        if (Heading1().IsMatch(markdown))
        {
            return markdown;
        }

        var firstLineEnd = markdown.IndexOf('\n', StringComparison.Ordinal);
        var firstLine = firstLineEnd < 0 ? markdown : markdown[..firstLineEnd];
        if (MarkdownSections.HeadingOf(firstLine) is { } opening && string.Equals(Squash(opening.Title), Squash(title), StringComparison.OrdinalIgnoreCase))
        {
            return string.Concat("# ", title.Trim(), markdown.AsSpan(firstLine.Length));
        }

        var builder = new StringBuilder();
        builder.Append("# ").Append(title.Trim()).Append("\n\n").Append(markdown);
        return builder.ToString();
    }

    private static string Squash(string text) => string.Join(' ', text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

    private static string CleanFenceOpener(string line)
    {
        var match = FenceOpener().Match(line);
        if (!match.Success)
        {
            return line;
        }

        // pandoc writes the classes of the block after the fence: "``` tla", or "``` {#id .tla .numberLines}".
        var language = CodeLanguages.Find(match.Groups["info"].Value.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        return match.Groups["fence"].Value + language;
    }

    // With what a list or a quotation writes in front of the fence, as MarkdownFence reads it.
    [GeneratedRegex(@"^(?<fence>(?:[ \t>]|(?:[-*+]|\d{1,9}[.)]) )*(?:`{3,}|~{3,}))(?<info>.*)$", RegexOptions.None, BookText.MatchTimeout)]
    private static partial Regex FenceOpener();

    [GeneratedRegex(@"^#{1,6}\s*$", RegexOptions.None, BookText.MatchTimeout)]
    private static partial Regex EmptyHeading();

    [GeneratedRegex(@"^# \S", RegexOptions.Multiline, BookText.MatchTimeout)]
    private static partial Regex Heading1();
}
