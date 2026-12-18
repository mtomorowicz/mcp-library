using System.Globalization;
using System.Text;
using Library.Core.Model;

namespace Library.Infrastructure.Indexing;

/// <summary>Renders the two levels of the generated index: one line per book for the shelf, one page per book with its chapters.</summary>
public static class BookPage
{
    public static string RelativePath(string slug) => $"index/books/{slug}.md";

    public static string Heading(Book book)
    {
        var by = book.Authors.Count == 0 ? "" : " — " + string.Join(", ", book.Authors);
        var year = book.Year is null ? "" : string.Create(CultureInfo.InvariantCulture, $" ({book.Year})");
        return book.Title + by + year;
    }

    /// <summary>
    /// The shelf line, read in bulk for every question: slug, tags and a short summary, about 70 tokens. The title would
    /// repeat the slug's words and the authors rarely help routing, so both stay on the book page; until a summary exists
    /// the heading stands in so the fallback still says what the book is.
    /// </summary>
    public static string ShelfLine(Book book, string? summary)
    {
        var sb = new StringBuilder();
        sb.Append("- ").Append(book.Slug);
        if (book.Tags.Count > 0)
        {
            sb.Append(" [").Append(string.Join(", ", book.Tags)).Append(']');
        }

        sb.Append(" — ").Append(string.IsNullOrWhiteSpace(summary) ? Heading(book) : summary.Trim());
        return sb.ToString();
    }

    /// <param name="summaries">Chapter summaries by ordinal; a chapter without one is listed by title alone.</param>
    public static string Render(Book book, string? summary, IReadOnlyList<TocEntry> chapters, IReadOnlyDictionary<int, string> summaries)
    {
        var sb = new StringBuilder();
        sb.Append("# ").Append(Heading(book)).Append("\n\n");
        sb.Append("slug: `").Append(book.Slug).Append('`');
        if (book.Tags.Count > 0)
        {
            sb.Append(" · tags: ").Append(string.Join(", ", book.Tags));
        }

        sb.Append(" · language: ").Append(book.Language).Append("\n\n");
        if (!string.IsNullOrWhiteSpace(summary))
        {
            sb.Append(summary.Trim()).Append("\n\n");
        }

        if (!string.IsNullOrWhiteSpace(book.Description))
        {
            sb.Append("Publisher's description: ").Append(book.Description.Trim()).Append("\n\n");
        }

        sb.Append("## Chapters\n\n");
        foreach (var chapter in chapters.Where(c => !c.Skip))
        {
            sb.Append(CultureInfo.InvariantCulture, $"- ch. {chapter.Ordinal}: {chapter.Title}");
            if (summaries.TryGetValue(chapter.Ordinal, out var text))
            {
                sb.Append(" — ").Append(text);
            }

            sb.Append('\n');
        }

        return sb.ToString();
    }

    /// <summary>Reads the chapter summaries back from a page that <see cref="Render"/> wrote; nothing else stores them by chapter.</summary>
    public static IReadOnlyDictionary<int, string> ReadSummaries(string page, IReadOnlyList<TocEntry> chapters)
    {
        var lines = page.Split('\n');
        var summaries = new Dictionary<int, string>();
        foreach (var chapter in chapters)
        {
            var prefix = string.Create(CultureInfo.InvariantCulture, $"- ch. {chapter.Ordinal}: {chapter.Title} — ");
            if (lines.FirstOrDefault(l => l.StartsWith(prefix, StringComparison.Ordinal)) is { } line)
            {
                summaries[chapter.Ordinal] = line[prefix.Length..];
            }
        }

        return summaries;
    }
}
