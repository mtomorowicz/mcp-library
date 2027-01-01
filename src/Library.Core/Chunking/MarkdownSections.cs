using System.Text.RegularExpressions;

namespace Library.Core.Chunking;

/// <summary>
/// Builds the heading tree of one chapter file. Line based on purpose: pandoc and marker emit ATX headings, and
/// the only structures that must never be cut are fenced code blocks and tables, which a fence-aware scan
/// recognises exactly. Headings deeper than level three stay in the body of the section above them.
/// </summary>
public static partial class MarkdownSections
{
    public const int MaxLevel = 3;

    public static ChapterDocument Parse(string bookTitle, string chapterTitle, string markdown)
    {
        var lines = markdown.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');
        var nodes = new List<Node>();
        var current = new Node(0, chapterTitle);
        var fence = default(MarkdownFence);
        foreach (var line in lines)
        {
            if (fence.Read(line) || fence.IsOpen)
            {
                current.Body.Add(line);
                continue;
            }

            if (HeadingOf(line) is { Level: <= MaxLevel } heading)
            {
                nodes.Add(current);
                current = new Node(heading.Level, heading.Title);
                continue;
            }

            current.Body.Add(line);
        }

        nodes.Add(current);

        var roots = new List<Node>();
        var stack = new Stack<Node>();
        foreach (var node in nodes)
        {
            if (node.Level == 0)
            {
                // Text before the first heading: kept only when there is some, under the chapter's own title.
                if (node.Body.Any(l => !string.IsNullOrWhiteSpace(l)))
                {
                    node.Level = 1;
                    roots.Add(node);
                    stack.Push(node);
                }

                continue;
            }

            while (stack.Count > 0 && stack.Peek().Level >= node.Level)
            {
                stack.Pop();
            }

            if (stack.Count == 0)
            {
                roots.Add(node);
            }
            else
            {
                stack.Peek().Children.Add(node);
            }

            stack.Push(node);
        }

        return new ChapterDocument(bookTitle, chapterTitle, roots.Select(Freeze).ToList());
    }

    /// <summary>
    /// Blank-line separated blocks; a fenced code block, a table or a displayed formula (between two lines that hold
    /// <c>$$</c> and nothing else) is always one block, and every top-level list item starts a new one so a long
    /// bullet list can be cut between items.
    /// </summary>
    public static IReadOnlyList<string> Blocks(string markdown)
    {
        var lines = markdown.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');
        var blocks = new List<string>();
        var block = new List<string>();
        var fence = default(MarkdownFence);
        var formula = false;
        for (var index = 0; index < lines.Length; index++)
        {
            var line = lines[index];

            // A "$$" that nothing closes before the next code block is text: taken for the start of a formula it
            // made one block of the rest of the section, code and all.
            if (!fence.IsOpen && IsFormulaDelimiter(line) && (formula || ClosesBeforeCode(lines, index + 1)))
            {
                // A row of a formula may start with "+" or "-" and is not a list item; it may be empty, too.
                if (!formula)
                {
                    Flush();
                }

                block.Add(line);
                if (formula)
                {
                    Flush();
                }

                formula = !formula;
                continue;
            }

            if (formula)
            {
                block.Add(line);
                continue;
            }

            if (fence.Read(line))
            {
                block.Add(line);
                if (!fence.IsOpen)
                {
                    Flush();
                }

                continue;
            }

            if (fence.IsOpen)
            {
                block.Add(line);
                continue;
            }

            if (string.IsNullOrWhiteSpace(line))
            {
                Flush();
                continue;
            }

            if (ListItem().IsMatch(line) && block.Count > 0 && !block[0].StartsWith('|'))
            {
                Flush();
            }

            block.Add(line);
        }

        Flush();
        return blocks;

        void Flush()
        {
            if (block.Count > 0)
            {
                blocks.Add(string.Join('\n', block));
                block.Clear();
            }
        }
    }

    public static bool IsFormulaDelimiter(string line) => line.AsSpan().Trim() is "$$";

    private static bool ClosesBeforeCode(string[] lines, int from)
    {
        for (var i = from; i < lines.Length && !MarkdownFence.IsFenceLine(lines[i]); i++)
        {
            if (IsFormulaDelimiter(lines[i]))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>Whether the line, or the first line of a block, is a code fence.</summary>
    public static bool IsFence(string text)
    {
        var end = text.IndexOf('\n', StringComparison.Ordinal);
        return MarkdownFence.IsFenceLine(end < 0 ? text : text[..end]);
    }

    /// <summary>
    /// The ATX heading on a line, if it is one. A closing run of hashes counts only after a space, so "## Why C#"
    /// keeps its title and "## Closed ##" loses the decoration.
    /// </summary>
    public static MarkdownHeading? HeadingOf(string line)
    {
        var match = Heading().Match(line);
        return match.Success ? new MarkdownHeading(match.Groups["hashes"].Length, match.Groups["title"].Value.Trim()) : null;
    }

    private static Section Freeze(Node node)
    {
        var body = string.Join('\n', node.Body).Trim('\n');
        return new Section(node.Level, node.Heading, body, node.Children.Select(Freeze).ToList());
    }

    private sealed class Node(int level, string heading)
    {
        public int Level { get; set; } = level;

        public string Heading { get; } = heading;

        public List<string> Body { get; } = [];

        public List<Node> Children { get; } = [];
    }

    [GeneratedRegex(@"^(?<hashes>#{1,6})\s+(?<title>.+?)(?:\s+#+)?\s*$")]
    private static partial Regex Heading();

    [GeneratedRegex(@"^(?:[-*+]|\d{1,3}[.)])\s")]
    private static partial Regex ListItem();
}

public readonly record struct MarkdownHeading(int Level, string Title);
