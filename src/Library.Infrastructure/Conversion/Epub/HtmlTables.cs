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
        html = UnwrapListings(html);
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

    // A table of one cell around a listing, or of a column of line numbers beside one (Sphinx and Pygments write
    // numbered listings that way), is a listing and not a table. Flattened into a cell it would be one line.
    private static string UnwrapListings(string html)
    {
        if (!html.Contains("<pre", StringComparison.OrdinalIgnoreCase))
        {
            return html;
        }

        var open = new Stack<Table>();
        List<(Table Table, int End)>? listings = null;
        foreach (Match tag in TableTag().Matches(html))
        {
            var closing = tag.ValueSpan[1] == '/';
            if (tag.Groups["name"].ValueSpan.Equals("table", StringComparison.OrdinalIgnoreCase))
            {
                if (!closing)
                {
                    open.Push(new Table(tag.Index, tag.Index + tag.Length));
                }
                else if (open.TryPop(out var table))
                {
                    if (open.TryPeek(out var outer))
                    {
                        outer.Nested = true;
                    }

                    if (table.IsListing(html))
                    {
                        (listings ??= []).Add((table, tag.Index + tag.Length));
                    }
                }
            }
            else if (open.TryPeek(out var table))
            {
                table.Cell(closing, closing ? tag.Index : tag.Index + tag.Length);
            }
        }

        if (listings is null)
        {
            return html;
        }

        var output = new StringBuilder(html.Length);
        var written = 0;
        foreach (var (table, end) in listings)
        {
            output.Append(html, written, table.Start - written).Append(table.Caption(html)).Append(html, table.Code.From, table.Code.To - table.Code.From);
            written = end;
        }

        return output.Append(html, written, html.Length - written).ToString();
    }

    private sealed class Table(int start, int contentStart)
    {
        private (int From, int To) first = (-1, -1);
        private (int From, int To) second = (-1, -1);
        private int cells;

        public int Start => start;

        public bool Nested { get; set; }

        public (int From, int To) Code { get; private set; }

        public void Cell(bool closing, int at)
        {
            if (!closing)
            {
                cells++;
                if (cells == 1)
                {
                    first = (at, -1);
                }
                else if (cells == 2)
                {
                    second = (at, -1);
                }
            }
            else if (cells == 1 && first.To < 0)
            {
                first.To = at;
            }
            else if (cells == 2 && second.To < 0)
            {
                second.To = at;
            }
        }

        public bool IsListing(string html)
        {
            if (Nested || first.To < 0 || cells is not (1 or 2))
            {
                return false;
            }

            Code = cells == 1 ? first : second;
            return Code.To >= 0
                && html.AsSpan(Code.From, Code.To - Code.From).Contains("<pre", StringComparison.OrdinalIgnoreCase)
                && (cells == 1 || IsLineNumbers(html.AsSpan(first.From, first.To - first.From)));
        }

        public string Caption(string html)
        {
            var head = html.AsSpan(contentStart, first.From - contentStart);
            var caption = head.IndexOf("<caption", StringComparison.OrdinalIgnoreCase);
            if (caption < 0)
            {
                return "";
            }

            head = head[caption..];
            var text = head.IndexOf('>') + 1;
            var close = head.IndexOf("</caption", StringComparison.OrdinalIgnoreCase);
            return text == 0 || close < text ? "" : $"<p>{head[text..close]}</p>";
        }

        private static bool IsLineNumbers(ReadOnlySpan<char> cell)
        {
            var digits = false;
            var inTag = false;
            foreach (var c in cell)
            {
                if (inTag || c == '<')
                {
                    inTag = c != '>';
                }
                else if (char.IsAsciiDigit(c))
                {
                    digits = true;
                }
                else if (!char.IsWhiteSpace(c))
                {
                    return false;
                }
            }

            return digits;
        }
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
