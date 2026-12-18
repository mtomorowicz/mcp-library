using Library.Core.Abstractions;
using Library.Infrastructure.Configuration;
using Library.Infrastructure.Conversion;
using Library.Infrastructure.Indexing;
using Microsoft.Extensions.Options;

namespace Library.Infrastructure.Pipeline;

/// <param name="Sources">Files that were moved out of <c>raw/</c>.</param>
public sealed record BookRemoval(bool FromIndex, bool MarkdownDeleted, IReadOnlyList<string> Sources)
{
    public bool Anything => FromIndex || MarkdownDeleted || Sources.Count > 0;
}

public sealed class BookRemover(ILibraryStore store, LibraryConverter converter, IndexGenerator generator, IOptions<LibraryOptions> library)
{
    public const string RemovedFolder = ".removed";

    /// <param name="markdown">Also delete the book's folder under <c>md/</c>.</param>
    /// <param name="sources">
    /// Also move its files from <c>raw/</c> to <c>raw/.removed/</c>. A source left there brings the book back with the next
    /// <c>add</c>, and so does another copy that was reported as its duplicate.
    /// </param>
    public async Task<BookRemoval> RemoveAsync(string slug, bool markdown, bool sources, CancellationToken cancellationToken)
    {
        // The slug names a folder that is about to be deleted.
        if (slug.Length == 0 || slug[0] == '.' || slug.AsSpan().ContainsAny('/', '\\'))
        {
            return new BookRemoval(false, false, []);
        }

        // First, because the copies of a book are found through its Markdown folder; a run that fails here can be repeated.
        var moved = sources ? await MoveSourcesAsync(slug, cancellationToken).ConfigureAwait(false) : [];
        var fromIndex = await store.DeleteBookAsync(slug, cancellationToken).ConfigureAwait(false);
        await generator.ForgetAsync(slug, cancellationToken).ConfigureAwait(false);

        var directory = Path.Combine(library.Value.DataRoot, "md", slug);
        var deleted = markdown && Directory.Exists(directory);
        if (deleted)
        {
            Directory.Delete(directory, recursive: true);
        }

        return new BookRemoval(fromIndex, deleted, moved);
    }

    private async Task<IReadOnlyList<string>> MoveSourcesAsync(string slug, CancellationToken cancellationToken)
    {
        var raw = Path.Combine(library.Value.DataRoot, "raw");
        if (!Directory.Exists(raw))
        {
            return [];
        }

        // What a dry run assigns to this slug is what the next add would put back under it.
        var plan = await converter.ConvertAsync(LibraryConverter.SourcesIn(raw), Path.Combine(library.Value.DataRoot, "md"), force: false, dryRun: true, overrides: null, progress: null, cancellationToken).ConfigureAwait(false);
        var moved = new List<string>();
        foreach (var source in plan.Where(r => string.Equals(r.Slug, slug, StringComparison.OrdinalIgnoreCase)).Select(r => r.Source))
        {
            var folder = Directory.CreateDirectory(Path.Combine(raw, RemovedFolder)).FullName;
            var name = Path.GetFileName(source);
            var target = Path.Combine(folder, name);
            for (var n = 2; File.Exists(target); n++)
            {
                target = Path.Combine(folder, FormattableString.Invariant($"{Path.GetFileNameWithoutExtension(name)}-{n}{Path.GetExtension(name)}"));
            }

            File.Move(source, target);
            moved.Add(name);
        }

        return moved;
    }
}
