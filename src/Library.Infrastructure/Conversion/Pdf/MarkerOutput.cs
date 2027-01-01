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
    /// what typesetting took out of its formulas. Code blocks are left as they are.
    /// </summary>
    public static List<PagedLine> Clean(IReadOnlyList<PagedLine> lines)
    {
        var result = new List<PagedLine>(lines.Count);
        var fence = default(MarkdownFence);
        var display = false;
        foreach (var line in lines)
        {
            var text = Anchor().Replace(line.Text, "");
            if (Watermark().IsMatch(text))
            {
                continue;
            }

            if (!fence.Read(text) && !fence.IsOpen)
            {
                text = TypesetMaths.Repair(text, ref display);
            }

            result.Add(new PagedLine(text, line.Page));
        }

        return result;
    }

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

    [GeneratedRegex(@"^\{(?<page>\d+)\}-{3,}\s*$")]
    private static partial Regex PageSeparator();

    [GeneratedRegex(@"<span\s+id=""[^""]*""\s*>\s*</span>")]
    private static partial Regex Anchor();

    [GeneratedRegex(@"^\s*Licensed to\s", RegexOptions.IgnoreCase)]
    private static partial Regex Watermark();

    [GeneratedRegex(@"!\[(?<alt>[^\]]*)\]\((?<name>[^/)\s]+\.(?:png|jpe?g|gif|webp))\)", RegexOptions.IgnoreCase)]
    private static partial Regex Image();
}
