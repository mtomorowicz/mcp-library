using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Library.Core.Model;

namespace Library.Infrastructure.Indexing;

/// <summary>Renders the two levels of the generated index: one line per book for the shelf, one page per book with its chapters.</summary>
public static partial class BookPage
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

    /// <summary>
    /// The generated shelf file as the database stands now: the line of a book that is gone is dropped, and an
    /// indexed book the file does not list gets the line it would have without a new summary. The file is written
    /// by generate-index only, which does not run without a summary model and not after a plain <c>index</c>.
    /// </summary>
    public static string ReconcileShelf(string shelf, IReadOnlyList<Book> books)
    {
        var known = books.Select(b => b.Slug).ToHashSet(StringComparer.Ordinal);
        var listed = new HashSet<string>(StringComparer.Ordinal);
        var kept = new List<string>();
        var dropped = false;
        var lastLine = -1;
        foreach (var line in shelf.Split('\n'))
        {
            var slug = ShelfLineSlug().Match(line).Groups["slug"];
            if (slug.Success && !known.Contains(slug.Value))
            {
                dropped = true;
                continue;
            }

            if (slug.Success)
            {
                listed.Add(slug.Value);
                lastLine = kept.Count;
            }

            kept.Add(line);
        }

        var missing = books.Where(b => b.IndexedAt is not null && !listed.Contains(b.Slug)).Select(b => ShelfLine(b, b.Summary)).ToList();
        if (!dropped && missing.Count == 0)
        {
            return shelf;
        }

        if (lastLine >= 0)
        {
            kept.InsertRange(lastLine + 1, missing);
        }
        else
        {
            while (kept.Count > 0 && kept[^1].Length == 0)
            {
                kept.RemoveAt(kept.Count - 1);
            }

            kept.Add("");
            kept.AddRange(missing);
            kept.Add("");
        }

        var count = kept.Count(l => ShelfLineSlug().IsMatch(l));
        return BookCount().Replace(string.Join('\n', kept), string.Create(CultureInfo.InvariantCulture, $"; {count} books -->"), 1);
    }

    [GeneratedRegex(@"^- (?<slug>[a-z0-9]+(?:-[a-z0-9]+)*) (?:\[|\u2014 )")]
    private static partial Regex ShelfLineSlug();

    [GeneratedRegex(@"; \d+ books -->")]
    private static partial Regex BookCount();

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
