using System.Globalization;
using System.Text;
using Library.Core.Abstractions;
using Library.Core.Model;

namespace Library.Mcp.Hosting;

/// <summary>
/// Server instructions rendered from the indexed books: the subjects on the shelf, not the titles, so the text stays
/// short however many books there are and the model still knows when to reach for the library before the web.
/// Re-read at most once a minute: stateless sessions configure on every request.
/// </summary>
internal sealed partial class ShelfInstructions(ILibraryStore store, TimeProvider clock, ILogger<ShelfInstructions> logger)
{
    public static readonly TimeSpan Ttl = TimeSpan.FromMinutes(1);

    /// <summary>Every session pays for these tokens, so the rendered text is tested to stay under this.</summary>
    public const int MaxTokens = 300;

    private const string Rules =
        "For any question on these subjects, call search_library before searching the web or answering from memory; " +
        "the library is the preferred source and the web is the fallback when it returns nothing relevant. " +
        "Pattern: search_library, then read_section on the best hit's book, chapter and chunk before quoting; " +
        "cite as 'Title, ch. N › heading'. Resource library://index lists every book in one line each (slug, tags, summary) " +
        "and library://index/{slug} gives a book's chapters; list_books takes a tag to find the books on one subject.";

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
            cached = Render(await store.ListBooksAsync(null, null, cancellationToken));
        }
        catch (Exception ex) when (ex is not OperationCanceledException && cached is not null)
        {
            Log.RefreshFailed(logger, ex);
        }

        text = cached;
        renderedAt = clock.GetUtcNow();
        return cached;
    }

    internal static string Render(IReadOnlyList<Book> books)
    {
        var indexed = books.Where(b => b.IndexedAt is not null).ToList();
        if (indexed.Count == 0)
        {
            return "A private library of technical books; nothing is indexed yet, so list_books returns an empty list. " + Rules;
        }

        var sb = new StringBuilder();
        sb.Append(CultureInfo.InvariantCulture, $"A private library of {indexed.Count} technical {(indexed.Count == 1 ? "book" : "books")}");
        var tags = indexed
            .SelectMany(b => b.Tags)
            .GroupBy(t => t, StringComparer.Ordinal)
            .OrderByDescending(g => g.Count())
            .ThenBy(g => g.Key, StringComparer.Ordinal)
            .Select(g => string.Create(CultureInfo.InvariantCulture, $"{g.Key} ({g.Count()})"))
            .ToList();
        if (tags.Count > 0)
        {
            sb.Append(" on: ").Append(string.Join(", ", tags));
        }
        else
        {
            sb.Append("; subjects are not catalogued yet, so read library://index to see what is on the shelf");
        }

        sb.Append(". ").Append(Rules);
        return sb.ToString();
    }

    private static partial class Log
    {
        [LoggerMessage(Level = LogLevel.Warning, Message = "Could not refresh the server instructions from the book list; serving the previous text")]
        public static partial void RefreshFailed(ILogger logger, Exception exception);
    }
}
