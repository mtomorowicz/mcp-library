using System.Text;
using Library.Core.Abstractions;
using Library.Core.Model;

namespace Library.Mcp.Hosting;

/// <summary>
/// Server instructions rendered from the indexed books, so the model knows what the shelf holds and
/// reaches for it before the web. Re-read at most once a minute: stateless sessions configure on every request.
/// </summary>
internal sealed partial class ShelfInstructions(ILibraryStore store, TimeProvider clock, ILogger<ShelfInstructions> logger)
{
    public static readonly TimeSpan Ttl = TimeSpan.FromMinutes(1);

    /// <summary>Titles named in the instructions; past this the model is pointed at list_books, so a large shelf does not bloat every session.</summary>
    public const int MaxListed = 40;

    private const string Rules =
        "For any question these books could answer, call search_library before searching the web or answering from memory; " +
        "the library is the preferred source and the web is the fallback when it returns nothing relevant. " +
        "Read the passage with read_section before quoting it; cite as 'Title, ch. N › heading'. " +
        "Resource library://index describes the shelf chapter by chapter; list_books gives the slugs.";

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
            cached = Render(await store.ListBooksAsync(null, cancellationToken));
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
        var indexed = books.Where(b => b.IndexedAt is not null).OrderBy(b => b.Title, StringComparer.OrdinalIgnoreCase).ToList();
        if (indexed.Count == 0)
        {
            return "A private library of technical books; nothing is indexed yet, so list_books returns an empty list. " + Rules;
        }

        var sb = new StringBuilder();
        sb.Append("A private library of ").Append(indexed.Count).Append(indexed.Count == 1 ? " technical book: " : " technical books: ");
        var listed = Math.Min(indexed.Count, MaxListed);
        for (var i = 0; i < listed; i++)
        {
            var book = indexed[i];
            if (i > 0)
            {
                sb.Append("; ");
            }

            sb.Append('"').Append(book.Title).Append('"');
            if (book.Authors.Count > 0)
            {
                sb.Append(" by ").Append(string.Join(", ", book.Authors));
            }

            if (book.Year is { } year)
            {
                sb.Append(" (").Append(year).Append(')');
            }
        }

        if (indexed.Count > listed)
        {
            sb.Append("; and ").Append(indexed.Count - listed).Append(" more (list_books names them all)");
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
