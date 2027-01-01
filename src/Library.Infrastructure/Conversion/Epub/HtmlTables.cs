using System.Text;
using System.Text.RegularExpressions;

namespace Library.Infrastructure.Conversion.Epub;

/// <summary>
/// Makes table cells hold inline content only. A Markdown pipe table cannot hold a paragraph, a list, a line break
/// or a code block, and with raw HTML off pandoc then writes the whole table as the literal <c>[TABLE]</c>: the
/// content is gone. A cell that holds another table is left alone; that one pandoc still cannot write.
/// </summary>
public static partial class HtmlTables
{
    /// <summary>What pandoc writes in place of a table it cannot express.</summary>
    public const string Lost = "[TABLE]";

    public static string Flatten(string html)
    {
        var output = new StringBuilder(html.Length);
        var written = 0;
        var cell = -1;
        foreach (Match tag in TableTag().Matches(html))
        {
            var closing = tag.ValueSpan[1] == '/';
            var name = tag.Groups["name"].ValueSpan;
            if (name.Equals("table", StringComparison.OrdinalIgnoreCase))
            {
                // The cell around a nested table is never flattened: its start is forgotten here.
                cell = -1;
            }
            else if (!closing)
            {
                cell = tag.Index + tag.Length;
            }
            else if (cell >= 0)
            {
                output.Append(html, written, cell - written).Append(Inline(html[cell..tag.Index]));
                written = tag.Index;
                cell = -1;
            }
        }

        return written == 0 ? html : output.Append(html, written, html.Length - written).ToString();
    }

    private static string Inline(string cell)
    {
        if (!Block().IsMatch(cell))
        {
            return cell;
        }

        // The pre-pass has left nothing but text inside <pre><code>; a cell has one line, so the code gets one too.
        var text = CodeBlock().Replace(cell, m => $"<code>{LineEnd().Replace(m.Groups["text"].Value.Trim(), " ")}</code>");
        text = ListItem().Replace(text, " \u2022 ");
        return Block().Replace(text, " ").Trim();
    }

    // [^<>] rather than [^>]: an unclosed tag then costs the distance to the next one, not the rest of the file.
    [GeneratedRegex(@"</?(?<name>table|td|th)\b[^<>]*>", RegexOptions.IgnoreCase, BookText.MatchTimeout)]
    private static partial Regex TableTag();

    // White space is matched in one place only, as part of the text: matched in three, a <pre> that is never closed
    // and holds a page of spaces took hours.
    [GeneratedRegex(@"<pre\b[^<>]*>(?:\s*<code\b[^<>]*>)?(?<text>[^<]*)(?:</code\s*>\s*)?</pre\s*>", RegexOptions.IgnoreCase, BookText.MatchTimeout)]
    private static partial Regex CodeBlock();

    [GeneratedRegex(@"<li\b[^<>]*>", RegexOptions.IgnoreCase, BookText.MatchTimeout)]
    private static partial Regex ListItem();

    [GeneratedRegex(@"</?(?:p|div|br|ul|ol|li|dl|dt|dd|blockquote|h[1-6]|section|figure|figcaption|hr|pre)\b[^<>]*>", RegexOptions.IgnoreCase, BookText.MatchTimeout)]
    private static partial Regex Block();

    [GeneratedRegex(@"\s*\n\s*", RegexOptions.None, BookText.MatchTimeout)]
    private static partial Regex LineEnd();
}
