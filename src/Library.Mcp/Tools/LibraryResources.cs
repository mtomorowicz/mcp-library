using System.ComponentModel;
using System.Globalization;
using System.Text;
using Library.Core.Abstractions;
using Library.Infrastructure.Configuration;
using Library.Mcp.Hosting;
using Microsoft.Extensions.Options;
using ModelContextProtocol.Server;

namespace Library.Mcp.Tools;

[McpServerResourceType]
internal sealed class LibraryResources(ILibraryStore store, IOptions<LibraryOptions> library, IOptions<McpOptions> mcp)
{
    [McpServerResource(UriTemplate = "library://index", Name = "index", Title = "Library index", MimeType = "text/markdown")]
    [Description("What is in the library: every book with its chapters, and a one-line summary per chapter when the index file has been generated.")]
    public async Task<string> Index(CancellationToken cancellationToken)
    {
        var path = Path.Combine(library.Value.DataRoot, mcp.Value.IndexFile);
        if (File.Exists(path))
        {
            return await File.ReadAllTextAsync(path, cancellationToken).ConfigureAwait(false);
        }

        return await RenderBookListAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Fallback until the generated index exists: the same facts list_books returns, as Markdown.</summary>
    internal async Task<string> RenderBookListAsync(CancellationToken cancellationToken)
    {
        var books = await store.ListBooksAsync(null, cancellationToken).ConfigureAwait(false);
        var sb = new StringBuilder("# Library\n\n");
        if (books.Count == 0)
        {
            sb.Append("No books have been indexed yet.\n");
            return sb.ToString();
        }

        foreach (var book in books)
        {
            var toc = await store.GetTocAsync(book.Slug, cancellationToken).ConfigureAwait(false);
            var by = book.Authors.Count == 0 ? "" : " — " + string.Join(", ", book.Authors);
            var year = book.Year is null ? "" : string.Create(CultureInfo.InvariantCulture, $" ({book.Year})");
            sb.Append(CultureInfo.InvariantCulture, $"## {book.Title}{by}{year}\n\nslug: `{book.Slug}`\n\n");
            foreach (var chapter in toc.Where(c => !c.Skip))
            {
                sb.Append(CultureInfo.InvariantCulture, $"- ch. {chapter.Ordinal}: {chapter.Title}\n");
            }

            sb.Append('\n');
        }

        return sb.ToString();
    }
}
