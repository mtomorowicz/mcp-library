using System.ComponentModel;
using System.Globalization;
using System.Text;
using Library.Core.Abstractions;
using Library.Core.Model;
using Library.Core.Search;
using Library.Infrastructure.Configuration;
using Library.Infrastructure.Indexing;
using Library.Infrastructure.Search;
using Library.Mcp.Hosting;
using Microsoft.Extensions.Options;
using ModelContextProtocol;
using ModelContextProtocol.Server;

namespace Library.Mcp.Tools;

/// <summary>
/// Two levels: the shelf (one line per book) and one page per book with its chapters. Both are served from the files
/// generate-index writes; until those exist the same facts are rendered from the database without summaries. The
/// shelf file is brought in line with the database on the way out: a book indexed since the file was written is
/// on the shelf whether or not a summary model has run.
/// </summary>
[McpServerResourceType]
internal sealed class LibraryResources(ILibraryStore store, IOptions<LibraryOptions> library, IOptions<McpOptions> mcp)
{
    [McpServerResource(UriTemplate = "library://index", Name = "index", Title = "Library index", MimeType = "text/markdown")]
    [Description("What is in the library: one line per book with authors, year, slug, subject tags and a short summary. Read it to pick books for search_library or a slug for library://index/{slug}.")]
    public async Task<string> Index(CancellationToken cancellationToken)
    {
        var path = Path.Combine(library.Value.DataRoot, mcp.Value.IndexFile);
        if (File.Exists(path))
        {
            var shelf = await File.ReadAllTextAsync(path, cancellationToken).ConfigureAwait(false);
            return BookPage.ReconcileShelf(shelf, await store.ListBooksAsync(null, null, cancellationToken).ConfigureAwait(false));
        }

        return await RenderShelfAsync(cancellationToken).ConfigureAwait(false);
    }

    [McpServerResource(UriTemplate = "library://index/{slug}", Name = "book", Title = "Book page", MimeType = "text/markdown")]
    [Description("One book in detail: summary, tags, publisher's description and every chapter with a one-line summary. Use it to choose a chapter for read_section or to confirm a book covers a topic before searching it.")]
    public async Task<string> Book(string slug, CancellationToken cancellationToken)
    {
        Book found;
        try
        {
            found = await BookLookup.RequireAsync(store, slug, cancellationToken).ConfigureAwait(false);
        }
        catch (UnknownBookException ex)
        {
            throw new McpException(ex.Message, ex);
        }

        var path = Path.Combine(library.Value.DataRoot, BookPage.RelativePath(found.Slug));
        if (File.Exists(path))
        {
            return await File.ReadAllTextAsync(path, cancellationToken).ConfigureAwait(false);
        }

        var toc = await store.GetTocAsync(found.Slug, cancellationToken).ConfigureAwait(false);
        return BookPage.Render(found, found.Summary, toc, new Dictionary<int, string>());
    }

    /// <summary>Fallback until the generated index exists: the shelf lines without summaries unless the database already holds one.</summary>
    internal async Task<string> RenderShelfAsync(CancellationToken cancellationToken)
    {
        var books = await store.ListBooksAsync(null, null, cancellationToken).ConfigureAwait(false);
        var sb = new StringBuilder("# Library\n\n");
        if (books.Count == 0)
        {
            sb.Append("No books have been indexed yet.\n");
            return sb.ToString();
        }

        sb.Append(CultureInfo.InvariantCulture, $"{books.Count} books; run generate-index for summaries and tags. Chapters are at library://index/{{slug}}.\n\n");
        foreach (var book in books)
        {
            sb.Append(BookPage.ShelfLine(book, book.Summary)).Append('\n');
        }

        return sb.ToString();
    }
}
