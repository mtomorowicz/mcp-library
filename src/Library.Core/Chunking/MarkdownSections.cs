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
        var inFence = false;
        foreach (var line in lines)
        {
            if (IsFence(line))
            {
                inFence = !inFence;
                current.Body.Add(line);
                continue;
            }

            var heading = inFence ? Match.Empty : Heading().Match(line);
            if (heading.Success && heading.Groups["hashes"].Length <= MaxLevel)
            {
                nodes.Add(current);
                current = new Node(heading.Groups["hashes"].Length, heading.Groups["title"].Value.Trim());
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
    /// Blank-line separated blocks; a fenced code block or a table is always one block, and every top-level list
    /// item starts a new one so a long bullet list can be cut between items.
    /// </summary>
    public static IReadOnlyList<string> Blocks(string markdown)
    {
        var lines = markdown.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');
        var blocks = new List<string>();
        var block = new List<string>();
        var inFence = false;
        foreach (var line in lines)
        {
            if (IsFence(line))
            {
                inFence = !inFence;
                block.Add(line);
                if (!inFence)
                {
                    Flush();
                }

                continue;
            }

            if (inFence)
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

    public static bool IsFence(string line) => Fence().IsMatch(line);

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

    [GeneratedRegex(@"^(?<hashes>#{1,6})\s+(?<title>.+?)\s*#*\s*$")]
    private static partial Regex Heading();

    [GeneratedRegex(@"^\s{0,3}(```|~~~)")]
    private static partial Regex Fence();

    [GeneratedRegex(@"^(?:[-*+]|\d{1,3}[.)])\s")]
    private static partial Regex ListItem();
}
