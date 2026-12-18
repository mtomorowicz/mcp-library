using System.Text;
using Library.Core.Model;
using Markdig;
using Markdig.Extensions.Tables;
using Markdig.Renderers.Html;
using Markdig.Syntax;
using Markdig.Syntax.Inlines;

namespace Library.Web.Reading;

/// <summary>
/// Book text as HTML. Tags in the text are shown and not interpreted, images come from the book's own assets, and links
/// lead to web and mail addresses only: the others pointed into the original file and have no target here.
/// </summary>
internal static class BookMarkdown
{
    public const string HitId = "hit";

    private static readonly MarkdownPipeline Pipeline = new MarkdownPipelineBuilder()
        .DisableHtml()
        .UsePipeTables()
        .UseTaskLists()
        .UseEmphasisExtras(Markdig.Extensions.EmphasisExtras.EmphasisExtraOptions.Strikethrough)
        .Build();

    public static string ToHtml(string slug, string markdown) => Render(slug, markdown, null);

    /// <summary>A whole chapter from its stored chunks, which follow each other without overlap. The chunk of a search hit is marked and gets an anchor.</summary>
    public static string ToHtml(string slug, IReadOnlyList<ChunkRecord> chunks, int? hit)
    {
        // Joined before parsing, so that a list or a link reference that spans two chunks stays whole.
        var text = new StringBuilder();
        (int From, int To)? marked = null;
        foreach (var chunk in chunks)
        {
            var from = text.Length;
            text.Append(chunk.Content.Trim());
            if (chunk.Ordinal == hit)
            {
                marked = (from, text.Length - 1);
            }

            text.Append("\n\n");
        }

        return Render(slug, text.ToString(), marked);
    }

    private static string Render(string slug, string markdown, (int From, int To)? marked)
    {
        var document = Markdown.Parse(markdown, Pipeline);
        foreach (var link in document.Descendants<LinkInline>().ToList())
        {
            if (link.IsImage && IsAsset(link.Url))
            {
                link.Url = $"/books/{slug}/{link.Url}";
            }
            else if (!link.IsImage && IsOutside(link.Url))
            {
                OpenElsewhere(link);
            }
            else
            {
                link.ReplaceBy(new ContainerInline());
            }
        }

        foreach (var link in document.Descendants<AutolinkInline>().ToList())
        {
            if (link.IsEmail || IsOutside(link.Url))
            {
                OpenElsewhere(link);
            }
            else
            {
                link.ReplaceBy(new LiteralInline(link.Url));
            }
        }

        foreach (var table in document.Descendants<Table>())
        {
            AlignByClass(table);
        }

        if (marked is { } range)
        {
            var first = true;
            foreach (var block in Within(document, range.From, range.To))
            {
                var attributes = block.GetAttributes();
                attributes.AddClass("hit");
                if (first)
                {
                    attributes.Id = HitId;
                    first = false;
                }
            }
        }

        return document.ToHtml(Pipeline);
    }

    private static bool IsAsset(string? url) => url is not null && url.StartsWith("assets/", StringComparison.Ordinal) && !url.Contains("..", StringComparison.Ordinal);

    private static bool IsOutside(string? url) => Uri.TryCreate(url, UriKind.Absolute, out var uri) && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps || uri.Scheme == Uri.UriSchemeMailto);

    /// <summary>Markdig aligns cells with a style attribute, which the page's policy forbids.</summary>
    private static void AlignByClass(Table table)
    {
        foreach (var row in table.OfType<TableRow>())
        {
            foreach (var (index, cell) in row.Index())
            {
                if (table.ColumnDefinitions.ElementAtOrDefault(index)?.Alignment is TableColumnAlign.Center or TableColumnAlign.Right)
                {
                    cell.GetAttributes().AddClass(table.ColumnDefinitions[index].Alignment == TableColumnAlign.Right ? "right" : "center");
                }
            }
        }

        foreach (var column in table.ColumnDefinitions)
        {
            column.Alignment = null;
        }
    }

    private static void OpenElsewhere(Inline link)
    {
        var attributes = link.GetAttributes();
        attributes.AddPropertyIfNotExist("target", "_blank");
        attributes.AddPropertyIfNotExist("rel", "noopener noreferrer");
    }

    /// <summary>The largest blocks that lie in the range; a list that only partly does contributes its items.</summary>
    private static IEnumerable<Block> Within(ContainerBlock parent, int from, int to)
    {
        foreach (var block in parent)
        {
            if (block.Span.End < from || block.Span.Start > to)
            {
                continue;
            }

            if (block is ContainerBlock container && (block.Span.Start < from || block.Span.End > to))
            {
                foreach (var inner in Within(container, from, to))
                {
                    yield return inner;
                }
            }
            else
            {
                yield return block;
            }
        }
    }
}
