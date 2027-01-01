using System.Globalization;
using System.Text;
using Library.Core.Abstractions;
using Library.Core.Model;
using Library.Infrastructure.Indexing;

namespace Library.Mcp.Hosting;

/// <summary>
/// Server instructions rendered from the indexed books: the subjects on the shelf by tag group, not the titles, so the
/// text stays short however many books there are and the model knows which questions the library answers.
/// Re-read at most once a minute: stateless sessions configure on every request.
/// </summary>
internal sealed partial class ShelfInstructions(ILibraryStore store, TagVocabulary vocabulary, TimeProvider clock, ILogger<ShelfInstructions> logger)
{
    public static readonly TimeSpan Ttl = TimeSpan.FromMinutes(1);

    /// <summary>Every session pays for these tokens, so the rendered text is tested to stay under this.</summary>
    public const int MaxTokens = 300;

    private const string Rules =
        "For conceptual questions on these subjects call search_library first; for current facts, versions and news use the web. " +
        "Then read_section on the best hit's book, chapter and chunk before quoting; cite with the hit's citation. " +
        "find_related shows what other books say about a hit. " +
        "Resource library://index lists every book in one line (slug, tags, summary), library://index/{slug} gives a book's chapters, " +
        "and list_books takes a tag to find the books on one subject.";

    private string? text;
    private DateTimeOffset renderedAt;

    // Two concurrent refreshes merely run the same cheap query twice; no lock needed.
    public async ValueTask<string> GetAsync(CancellationToken cancellationToken)
    {
        var cached = text;
        if (cached is not null && clock.GetUtcNow() - renderedAt < Ttl)
        {
            return cached;
        }

        try
        {
            cached = Render(await store.ListBooksAsync(null, null, cancellationToken), vocabulary);
        }
        catch (Exception ex) when (ex is not OperationCanceledException && cached is not null)
        {
            Log.RefreshFailed(logger, ex);
        }

        text = cached;
        renderedAt = clock.GetUtcNow();
        return cached;
    }

    /// <summary>One sentence per tag group with its book count and tags by frequency; per-tag counts are left to list_books to stay inside the budget.</summary>
    internal static string Render(IReadOnlyList<Book> books, TagVocabulary vocabulary)
    {
        var indexed = books.Where(b => b.IndexedAt is not null).ToList();
        if (indexed.Count == 0)
        {
            return "A private library of technical books; nothing is indexed yet, so list_books returns an empty list. " + Rules;
        }

        var sb = new StringBuilder();
        sb.Append(CultureInfo.InvariantCulture, $"A private library of {indexed.Count} technical {Books(indexed.Count)}");
        var groups = indexed
            .SelectMany(b => b.Tags.Select(t => (Book: b.Slug, Tag: t, Group: vocabulary.GroupOf(t))))
            .GroupBy(x => x.Group, StringComparer.Ordinal)
            .Select(g => (
                Group: g.Key,
                Books: g.Select(x => x.Book).Distinct(StringComparer.Ordinal).Count(),
                Tags: g.GroupBy(x => x.Tag, StringComparer.Ordinal).OrderByDescending(t => t.Count()).ThenBy(t => t.Key, StringComparer.Ordinal).Select(t => t.Key).ToList()))
            .OrderBy(g => GroupOrder(vocabulary, g.Group))
            .ThenBy(g => g.Group, StringComparer.Ordinal)
            .ToList();
        if (groups.Count == 0)
        {
            sb.Append("; subjects are not catalogued yet, so read library://index to see what is on the shelf. ");
        }
        else
        {
            sb.Append(". ");
            foreach (var group in groups)
            {
                sb.Append(CultureInfo.InvariantCulture, $"{group.Group} ({group.Books} {Books(group.Books)}): {string.Join(", ", group.Tags)}. ");
            }
        }

        sb.Append(Rules);
        return sb.ToString();
    }

    private static string Books(int count) => count == 1 ? "book" : "books";

    /// <summary>Groups in the vocabulary's order; a group the file does not know (the fallback) comes last.</summary>
    private static int GroupOrder(TagVocabulary vocabulary, string group)
    {
        var groups = vocabulary.Groups;
        for (var i = 0; i < groups.Count; i++)
        {
            if (string.Equals(groups[i], group, StringComparison.Ordinal))
            {
                return i;
            }
        }

        return int.MaxValue;
    }

    private static partial class Log
    {
        [LoggerMessage(Level = LogLevel.Warning, Message = "Could not refresh the server instructions from the book list; serving the previous text")]
        public static partial void RefreshFailed(ILogger logger, Exception exception);
    }
}
