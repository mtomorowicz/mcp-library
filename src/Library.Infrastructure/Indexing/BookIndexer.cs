using Library.Core.Abstractions;
using Library.Core.Chunking;
using Library.Core.Model;
using Library.Core.Text;
using Library.Infrastructure.Configuration;
using Library.Infrastructure.Conversion;
using Library.Infrastructure.Markdown;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Library.Infrastructure.Indexing;

/// <param name="Embedded">Chunks sent to the embedding server in this run.</param>
/// <param name="Unchanged">Chunks whose id and content hash already matched.</param>
/// <param name="Error">Set when the book could not be indexed; the other books in the run are unaffected.</param>
public sealed record IndexReport(string Slug, int Chapters, int Chunks, int Embedded, int Unchanged, int Removed, TimeSpan Elapsed, string? Error = null);

/// <summary>
/// Drives <c>index</c>: chapter Markdown → heading tree → chunks → diff against the store by id and content hash →
/// embed only what changed → replace the chapter in one transaction. Re-running on an unchanged book embeds nothing.
/// </summary>
public sealed partial class BookIndexer(
    ILibraryStore store,
    IChunker chunker,
    BatchEmbedder embedder,
    IOptions<LibraryOptions> library,
    IOptions<ModelsOptions> models,
    ILogger<BookIndexer> logger)
{
    public Task<IReadOnlyList<IndexReport>> IndexAsync(string? slug, bool force, CancellationToken cancellationToken) =>
        IndexAsync(slug is null ? null : [slug], force, progress: null, cancellationToken);

    /// <param name="slugs">Only these books; null for every converted one.</param>
    /// <param name="progress">Called with a slug and null when its turn comes, and with its report when it is done.</param>
    public async Task<IReadOnlyList<IndexReport>> IndexAsync(IReadOnlyCollection<string>? slugs, bool force, Action<string, IndexReport?>? progress, CancellationToken cancellationToken)
    {
        var markdownRoot = Path.Combine(library.Value.DataRoot, "md");
        var reports = new List<IndexReport>();
        foreach (var (directory, manifest) in BookManifestFile.Enumerate(markdownRoot))
        {
            if (slugs?.Contains(manifest.Book.Slug, StringComparer.OrdinalIgnoreCase) == false)
            {
                continue;
            }

            progress?.Invoke(manifest.Book.Slug, null);

            var started = System.Diagnostics.Stopwatch.GetTimestamp();
            try
            {
                reports.Add(await IndexBookAsync(directory, manifest, force, cancellationToken).ConfigureAwait(false));
            }
            catch (Exception ex) when (ServiceOutage.Identify(ex, cancellationToken) is not null)
            {
                throw new ServiceUnavailableException(ServiceOutage.Identify(ex, cancellationToken)!, ex);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // A missing chapter file, a rejected embedding batch or a bad manifest fails this book only.
                Log.BookFailed(logger, ex, manifest.Book.Slug);
                reports.Add(new IndexReport(manifest.Book.Slug, 0, 0, 0, 0, 0, System.Diagnostics.Stopwatch.GetElapsedTime(started), $"{ex.GetType().Name}: {ex.Message}"));
            }

            progress?.Invoke(manifest.Book.Slug, reports[^1]);
        }

        return reports;
    }

    private async Task<IndexReport> IndexBookAsync(string directory, BookManifest manifest, bool force, CancellationToken cancellationToken)
    {
        var started = System.Diagnostics.Stopwatch.GetTimestamp();
        var slug = manifest.Book.Slug;
        var embedModel = models.Value.EmbedModel;
        var bookId = await store.UpsertBookAsync(manifest.Book, cancellationToken).ConfigureAwait(false);
        var book = await store.GetBookAsync(slug, cancellationToken).ConfigureAwait(false);

        // A different model or chunker invalidates every stored vector; ids and hashes alone would not notice a model change.
        var rebuild = force
            || book?.EmbedModel is not null && !string.Equals(book.EmbedModel, embedModel, StringComparison.Ordinal)
            || book?.ChunkerVersion is not null && book.ChunkerVersion != chunker.Version;
        if (rebuild)
        {
            Log.Rebuilding(logger, slug);
            await store.DeleteChunksAsync(bookId, cancellationToken).ConfigureAwait(false);
        }

        var existing = (await store.GetChunkHashesAsync(bookId, cancellationToken).ConfigureAwait(false))
            .ToLookup(h => h.Chapter);
        var textSearchConfig = TextSearchConfig.For(manifest.Book.Language);

        // Before the chapters as well as after them: a chapter that takes the address of another would keep that
        // one's number until the end of the book, and for good when the run stops half-way.
        var inBookOrder = manifest.Chapters.OrderBy(c => c.Ordinal).ToList();
        var numbers = ChapterNumbers.Of(inBookOrder.Select(c => c.Title).ToList());
        var byOrdinal = new Dictionary<int, int?>();
        for (var i = 0; i < inBookOrder.Count; i++)
        {
            byOrdinal[inBookOrder[i].Ordinal] = numbers[i];
        }

        await store.SetChapterNumbersAsync(bookId, byOrdinal, cancellationToken).ConfigureAwait(false);

        var totalChunks = 0;
        var embedded = 0;
        var unchangedTotal = 0;
        foreach (var chapter in manifest.Chapters)
        {
            var row = new Chapter(0, bookId, chapter.Ordinal, chapter.Title, $"{slug}/{chapter.RelativePath}", chapter.Tokens, chapter.SkipIndex);
            if (chapter.SkipIndex)
            {
                await store.ReplaceChapterAsync(bookId, row, [], textSearchConfig, cancellationToken).ConfigureAwait(false);
                continue;
            }

            var content = await File.ReadAllTextAsync(Path.Combine(directory, chapter.RelativePath), cancellationToken).ConfigureAwait(false);
            var (_, body) = ChapterFrontMatter.Parse(content);
            var document = MarkdownSections.Parse(manifest.Book.Title, chapter.Title, body);
            var chunks = chunker.Chunk(slug, chapter.Ordinal, document);
            totalChunks += chunks.Count;

            var known = existing[chapter.Ordinal].ToDictionary(h => h.Id, h => h.ContentSha256, StringComparer.Ordinal);
            var unchanged = chunks.Where(c => known.TryGetValue(c.Id, out var hash) && hash == c.ContentSha256).ToList();
            var changed = chunks.Except(unchanged).ToList();
            // A corrected book.json language changes no text, but the chunks must be stored under the new configuration.
            var relabel = existing[chapter.Ordinal].Any(h => !string.Equals(h.TextSearchConfig, textSearchConfig, StringComparison.Ordinal));
            if (changed.Count == 0 && unchanged.Count == known.Count && !relabel)
            {
                unchangedTotal += unchanged.Count;
                continue;
            }

            var vectors = new Dictionary<string, ReadOnlyMemory<float>>(
                await store.GetEmbeddingsAsync(unchanged.Select(c => c.Id).ToList(), cancellationToken).ConfigureAwait(false), StringComparer.Ordinal);
            if (changed.Count > 0)
            {
                var fresh = await embedder.EmbedAsync(changed.Select(c => c.EmbedText).ToList(), cancellationToken).ConfigureAwait(false);
                for (var i = 0; i < changed.Count; i++)
                {
                    vectors[changed[i].Id] = fresh[i];
                }
            }

            var embeddedChunks = chunks.Select(c => new EmbeddedChunk(c, vectors[c.Id])).ToList();
            await store.ReplaceChapterAsync(bookId, row, embeddedChunks, textSearchConfig, cancellationToken).ConfigureAwait(false);
            embedded += changed.Count;
            unchangedTotal += unchanged.Count;
            Log.ChapterIndexed(logger, slug, chapter.Ordinal, chunks.Count, changed.Count);
        }

        await store.DeleteChaptersExceptAsync(bookId, manifest.Chapters.Select(c => c.Ordinal).ToList(), cancellationToken).ConfigureAwait(false);

        // For every chapter, also one whose text did not change: a book indexed before the column existed has none.
        await store.SetChapterNumbersAsync(bookId, byOrdinal, cancellationToken).ConfigureAwait(false);
        await store.MarkIndexedAsync(bookId, embedModel, chunker.Version, cancellationToken).ConfigureAwait(false);

        var removed = Math.Max(0, existing.Sum(g => g.Count()) - unchangedTotal);
        var elapsed = System.Diagnostics.Stopwatch.GetElapsedTime(started);
        Log.BookIndexed(logger, slug, totalChunks, embedded, elapsed.TotalSeconds);
        return new IndexReport(slug, manifest.Chapters.Count, totalChunks, embedded, unchangedTotal, removed, elapsed);
    }

    private static partial class Log
    {
        [LoggerMessage(Level = LogLevel.Information, Message = "{Slug}: model or chunker changed, or forced; dropping stored chunks")]
        public static partial void Rebuilding(ILogger logger, string slug);

        [LoggerMessage(Level = LogLevel.Debug, Message = "{Slug}: chapter {Ordinal} has {Chunks} chunks, {Embedded} embedded")]
        public static partial void ChapterIndexed(ILogger logger, string slug, int ordinal, int chunks, int embedded);

        [LoggerMessage(Level = LogLevel.Information, Message = "{Slug}: {Chunks} chunks, {Embedded} embedded in {Seconds:F1} s")]
        public static partial void BookIndexed(ILogger logger, string slug, int chunks, int embedded, double seconds);

        [LoggerMessage(Level = LogLevel.Error, Message = "{Slug}: indexing failed; continuing with the next book")]
        public static partial void BookFailed(ILogger logger, Exception exception, string slug);
    }
}
