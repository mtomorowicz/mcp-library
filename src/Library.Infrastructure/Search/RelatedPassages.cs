using Library.Core.Abstractions;
using Library.Core.Model;
using Library.Core.Search;
using Library.Infrastructure.Configuration;
using Microsoft.Extensions.Options;

namespace Library.Infrastructure.Search;

/// <param name="Source">The passage that was asked about, as a search hit would name it.</param>
/// <param name="Hits">Nearest first; the score is the cosine similarity to the source passage.</param>
public sealed record RelatedOutcome(SearchHit Source, IReadOnlyList<SearchHit> Hits);

/// <summary>
/// The passages nearest in meaning to one passage, from the vectors the index already holds: no model server is
/// asked, so it answers while they are down, and "what do the other books say about this" needs no second query.
/// </summary>
public sealed class RelatedPassages(ILibraryStore store, ISearchBackend backend, IOptions<SearchOptions> options)
{
    public async Task<RelatedOutcome> FindAsync(string slug, int chapter, int chunk, int topK, bool sameBook, CancellationToken cancellationToken)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(topK, 1);
        var search = options.Value;
        var book = await BookLookup.RequireAsync(store, slug, cancellationToken).ConfigureAwait(false);
        var toc = await store.GetTocAsync(book.Slug, cancellationToken).ConfigureAwait(false);
        if (toc.All(t => t.Ordinal != chapter))
        {
            throw new UnknownChapterException(book.Slug, chapter, toc.Select(t => t.Ordinal).ToList());
        }

        var found = await store.ReadChunksAsync(book.Slug, chapter, chunk, chunk, cancellationToken).ConfigureAwait(false);
        var source = found.Count > 0
            ? found[0]
            : throw new ArgumentException($"Chapter {chapter} of '{book.Slug}' has no chunk {chunk}; take book, chapter and chunkOrdinal from a search hit", nameof(chunk));
        var vector = (await store.GetEmbeddingsAsync([source.Id], cancellationToken).ConfigureAwait(false))[source.Id];

        List<int>? among = null;
        if (!sameBook)
        {
            among = (await store.ListBooksAsync(null, null, cancellationToken).ConfigureAwait(false)).Where(b => b.Id != book.Id).Select(b => b.Id).ToList();
            if (among.Count == 0)
            {
                return new RelatedOutcome(Hit(source, 1, search), []);
            }
        }

        var candidates = await backend.FindCandidatesAsync(vector, "", among, SearchMode.Dense, cancellationToken).ConfigureAwait(false);
        var ids = candidates.Dense.Where(id => !string.Equals(id, source.Id, StringComparison.Ordinal)).ToList();
        var chunks = await backend.LoadChunksAsync(ids, cancellationToken).ConfigureAwait(false);
        var vectors = await store.GetEmbeddingsAsync(ids, cancellationToken).ConfigureAwait(false);
        var ranked = chunks
            .Where(c => vectors.ContainsKey(c.Id))
            .Select(c => (Chunk: c, Score: Cosine(vector.Span, vectors[c.Id].Span)))
            .OrderByDescending(c => c.Score)
            .ToList();

        // Capped per book also inside the source's own book: its nearest passages are the ones beside it.
        var hits = BookDiversity.Cap(ranked, c => c.Chunk.Book, search.MaxHitsPerBook, topK).Select(c => Hit(c.Chunk, c.Score, search)).ToList();
        return new RelatedOutcome(Hit(source, 1, search), hits);
    }

    private static SearchHit Hit(ChunkRecord chunk, double score, SearchOptions search) => new(
        chunk.Book,
        chunk.BookTitle,
        chunk.Chapter,
        chunk.HeadingPath,
        chunk.Ordinal,
        Math.Round(score, 4),
        Excerpt.Of(chunk.Content, search.ExcerptChars),
        Citation.Of(chunk.BookTitle, chunk.ChapterNumber, chunk.ChapterTitle, chunk.HeadingPath),
        ReaderLink.To(search.ReaderUrl, chunk.Book, chunk.Chapter, chunk.Ordinal));

    private static double Cosine(ReadOnlySpan<float> a, ReadOnlySpan<float> b)
    {
        double dot = 0, normA = 0, normB = 0;
        for (var i = 0; i < a.Length && i < b.Length; i++)
        {
            dot += a[i] * b[i];
            normA += a[i] * a[i];
            normB += b[i] * b[i];
        }

        return normA == 0 || normB == 0 ? 0 : dot / Math.Sqrt(normA * normB);
    }
}
