using System.Text.Json;
using System.Text.RegularExpressions;
using Library.Core.Chunking;

namespace Library.Infrastructure.Conversion.Pdf;

/// <summary>One line of marker's Markdown with the 1-based page it was printed on.</summary>
public readonly record struct PagedLine(string Text, int Page);

/// <summary>Reads what <c>marker_single --output_format markdown --paginate_output</c> writes.</summary>
public static partial class MarkerOutput
{
    /// <summary>Strips the <c>{N}----</c> page separators and tags every remaining line with its page.</summary>
    public static List<PagedLine> ReadLines(string markdown)
    {
        var page = 1;
        var lines = new List<PagedLine>();
        foreach (var raw in markdown.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n'))
        {
            var separator = PageSeparator().Match(raw);
            if (separator.Success)
            {
                page = int.Parse(separator.Groups["page"].Value, System.Globalization.CultureInfo.InvariantCulture) + 1;
                continue;
            }

            lines.Add(new PagedLine(raw, page));
        }

        return lines;
    }

    /// <summary>
    /// Drops what the PDF carried but the book does not (link anchors, per-copy licence watermarks) and puts back
    /// what typesetting took out of its formulas. Code blocks are left as they are. A displayed formula, which
    /// marker opens with <c>$$</c> at the start of a line and closes with <c>$$</c> at the end of one, gets each of
    /// the two on a line of its own: that is the form the reader and the chunker know as a formula.
    /// </summary>
    public static List<PagedLine> Clean(IReadOnlyList<PagedLine> lines)
    {
        var result = new List<PagedLine>(lines.Count);
        var fence = default(MarkdownFence);
        for (var i = 0; i < lines.Count; i++)
        {
            var text = Anchor().Replace(lines[i].Text, "");
            if (Watermark().IsMatch(text))
            {
                continue;
            }

            if (fence.Read(text) || fence.IsOpen)
            {
                result.Add(new PagedLine(text, lines[i].Page));
                continue;
            }

            var close = FormulaEnd(lines, i);
            if (close < 0)
            {
                result.Add(new PagedLine(TypesetMaths.Repair(text), lines[i].Page));
                continue;
            }

            // With the indent of the line it opened on: a formula inside a list item stays inside it.
            var indent = text[..(text.Length - text.TrimStart().Length)];
            result.Add(new PagedLine(indent + "$$", lines[i].Page));
            for (var row = i; row <= close; row++)
            {
                var content = lines[row].Text.Trim();
                content = row == i ? content[2..] : content;
                content = row == close ? content[..^2] : content;
                if (!string.IsNullOrWhiteSpace(content))
                {
                    result.Add(new PagedLine(indent + TypesetMaths.Tighten(content.Trim()), lines[row].Page));
                }
            }

            result.Add(new PagedLine(indent + "$$", lines[close].Page));
            i = close;
        }

        return result;
    }

    /// <summary>
    /// The line that closes the displayed formula opening at this line, or -1. Two dollar signs elsewhere in a line,
    /// or at its start with no closing pair before the paragraph ends, are prices or a shell variable.
    /// </summary>
    private static int FormulaEnd(IReadOnlyList<PagedLine> lines, int open)
    {
        var first = lines[open].Text.AsSpan().Trim();
        if (!first.StartsWith("$$"))
        {
            return -1;
        }

        if (first.Length > 4 && first.EndsWith("$$"))
        {
            return first[2..^2].Contains("$$", StringComparison.Ordinal) ? -1 : open;
        }

        for (var i = open + 1; i < lines.Count && i <= open + MaxFormulaLines; i++)
        {
            if (MarkdownFence.IsFenceLine(lines[i].Text))
            {
                return -1;
            }

            var line = lines[i].Text.AsSpan().Trim();
            if (line.IsEmpty || line.StartsWith("$$"))
            {
                return line is "$$" && (i > open + 1 || first.Length > 2) ? i : -1;
            }

            if (line.EndsWith("$$"))
            {
                return i;
            }
        }

        return -1;
    }

    // A blank line ends the search long before this; the limit is for a file that has none.
    private const int MaxFormulaLines = 2000;

    /// <summary>Image references marker writes next to the Markdown; relative names only.</summary>
    public static IReadOnlySet<string> ImageNames(string markdown) =>
        Image().Matches(markdown).Select(m => m.Groups["name"].Value).ToHashSet(StringComparer.Ordinal);

    public static string RewriteImageLinks(string markdown, string assetsFolder) =>
        Image().Replace(markdown, m => $"![{m.Groups["alt"].Value}]({assetsFolder}/{m.Groups["name"].Value})");

    /// <summary>Heading titles from <c>*_meta.json</c>, in reading order; empty when the file is missing or unreadable.</summary>
    public static IReadOnlyList<string> TableOfContents(string metaPath)
    {
        if (!File.Exists(metaPath))
        {
            return [];
        }

        try
        {
            using var document = JsonDocument.Parse(File.ReadAllText(metaPath));
            if (!document.RootElement.TryGetProperty("table_of_contents", out var toc) || toc.ValueKind != JsonValueKind.Array)
            {
                return [];
            }

            return toc.EnumerateArray()
                .Select(e => e.TryGetProperty("title", out var t) ? t.GetString() : null)
                .Where(t => !string.IsNullOrWhiteSpace(t))
                .Select(t => t!.Trim())
                .ToList();
        }
        catch (JsonException)
        {
            return [];
        }
    }

    [GeneratedRegex(@"^\{(?<page>\d+)\}-{3,}\s*$", RegexOptions.None, BookText.MatchTimeout)]
    private static partial Regex PageSeparator();

    [GeneratedRegex(@"<span\s+id=""[^""]*""\s*>\s*</span>", RegexOptions.None, BookText.MatchTimeout)]
    private static partial Regex Anchor();

    [GeneratedRegex(@"^\s*Licensed to\s", RegexOptions.IgnoreCase, BookText.MatchTimeout)]
    private static partial Regex Watermark();

    [GeneratedRegex(@"!\[(?<alt>[^\]]*)\]\((?<name>[^/)\s]+\.(?:png|jpe?g|gif|webp))\)", RegexOptions.IgnoreCase, BookText.MatchTimeout)]
    private static partial Regex Image();
}
