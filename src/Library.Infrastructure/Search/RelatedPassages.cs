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
    private const int MaxRounds = 4;

    public async Task<RelatedOutcome> FindAsync(string slug, int chapter, int chunk, int topK, bool sameBook, CancellationToken cancellationToken)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(topK, 1);
        var search = options.Value;
        var book = await BookLookup.RequireAsync(store, slug, cancellationToken).ConfigureAwait(false);
        var toc = await store.GetTocAsync(book.Slug, cancellationToken).ConfigureAwait(false);
        var entry = toc.FirstOrDefault(t => t.Ordinal == chapter) ?? throw new UnknownChapterException(book.Slug, chapter, toc.Select(t => t.Ordinal).ToList());
        if (entry.Skip)
        {
            throw new ArgumentException($"Chapter {chapter} of '{book.Slug}' is kept out of search, so its passages have no neighbours; give the book, chapter and chunkOrdinal of a search hit");
        }

        var found = await store.ReadChunksAsync(book.Slug, chapter, chunk, chunk, cancellationToken).ConfigureAwait(false);
        var source = found.Count > 0
            ? found[0]
            : throw new ArgumentException($"Chapter {chapter} of '{book.Slug}' has no chunk {chunk}; take book, chapter and chunkOrdinal from a search hit");
        var vector = (await store.GetEmbeddingsAsync([source.Id], cancellationToken).ConfigureAwait(false))[source.Id];

        var books = await store.ListBooksAsync(null, null, cancellationToken).ConfigureAwait(false);
        var among = books.Where(b => sameBook || b.Id != book.Id).Select(b => b.Id).ToList();
        var nearest = new Dictionary<string, (ChunkRecord Chunk, double Score)>(StringComparer.Ordinal);
        List<(ChunkRecord Chunk, double Score)> taken = [];

        // One pool holds the nearest passages of the whole shelf, and a large book or a second edition of the source
        // can fill it alone. The books that have their share are then left out and the rest is asked again.
        for (var round = 0; round < MaxRounds && among.Count > 0; round++)
        {
            var candidates = await backend.FindCandidatesAsync(vector, "", among, SearchMode.Dense, cancellationToken).ConfigureAwait(false);
            var ids = candidates.Dense.Where(id => !string.Equals(id, source.Id, StringComparison.Ordinal) && !nearest.ContainsKey(id)).ToList();
            var chunks = await backend.LoadChunksAsync(ids, cancellationToken).ConfigureAwait(false);
            var vectors = await store.GetEmbeddingsAsync(ids, cancellationToken).ConfigureAwait(false);
            foreach (var candidate in chunks.Where(c => vectors.ContainsKey(c.Id)))
            {
                nearest[candidate.Id] = (candidate, Cosine(vector.Span, vectors[candidate.Id].Span));
            }

            // Capped per book also inside the source's own book: its nearest passages are the ones beside it.
            taken = BookDiversity.Cap(nearest.Values.OrderByDescending(c => c.Score), c => c.Chunk.Book, search.MaxHitsPerBook, topK);
            if (taken.Count >= topK || search.MaxHitsPerBook <= 0 || candidates.Dense.Count < search.DenseLimit)
            {
                break;
            }

            var full = nearest.Values.GroupBy(c => c.Chunk.Book, StringComparer.Ordinal).Where(g => g.Count() >= search.MaxHitsPerBook).Select(g => g.Key).ToHashSet(StringComparer.Ordinal);
            var before = among.Count;
            among = among.Where(id => books.Any(b => b.Id == id && !full.Contains(b.Slug))).ToList();
            if (among.Count == before)
            {
                break;
            }
        }

        return new RelatedOutcome(Hit(source, 1, search), taken.Select(c => Hit(c.Chunk, c.Score, search)).ToList());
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
