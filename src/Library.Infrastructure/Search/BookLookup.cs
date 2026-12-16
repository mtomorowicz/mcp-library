using Library.Core.Abstractions;
using Library.Core.Model;
using Library.Core.Search;

namespace Library.Infrastructure.Search;

internal static class BookLookup
{
    /// <summary>The book for a slug, or an <see cref="UnknownBookException"/> naming the three closest slugs.</summary>
    public static async Task<Book> RequireAsync(ILibraryStore store, string slug, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(slug);
        var book = await store.GetBookAsync(slug.Trim(), cancellationToken).ConfigureAwait(false);
        if (book is not null)
        {
            return book;
        }

        var known = await store.ListBooksAsync(null, null, cancellationToken).ConfigureAwait(false);
        throw new UnknownBookException(slug, SlugSuggestions.Nearest(slug, known.Select(b => b.Slug)));
    }
}
