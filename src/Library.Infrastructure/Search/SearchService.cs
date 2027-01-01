using System.Diagnostics;
using Library.Core.Abstractions;
using Library.Core.Model;
using Library.Core.Search;
using Library.Infrastructure.Configuration;
using Library.Infrastructure.Telemetry;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Library.Infrastructure.Search;

/// <summary>Embed the query → one SQL round trip for both candidate lists → RRF in Core → cross-encoder rerank → top-k with excerpts.</summary>
public sealed partial class SearchService(
    ILibraryStore store,
    IEmbeddingClient embeddings,
    ISearchBackend backend,
    IRerankClient reranker,
    IOptions<SearchOptions> options,
    ILogger<SearchService> logger)
{
    public async Task<IReadOnlyList<SearchHit>> SearchAsync(SearchRequest request, CancellationToken cancellationToken) =>
        (await SearchWithBooksAsync(request, cancellationToken).ConfigureAwait(false)).Hits;

    public async Task<SearchOutcome> SearchWithBooksAsync(SearchRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentException.ThrowIfNullOrWhiteSpace(request.Query);
        ArgumentOutOfRangeException.ThrowIfLessThan(request.TopK, 1);
        var search = options.Value;
        var started = Stopwatch.GetTimestamp();

        var bookIds = await ResolveBooksAsync(request.Books, request.Tag, cancellationToken).ConfigureAwait(false);
        var embedding = request.Mode == SearchMode.Lexical
            ? ReadOnlyMemory<float>.Empty
            : (await embeddings.EmbedAsync([request.Query], cancellationToken).ConfigureAwait(false))[0];

        var candidates = await backend.FindCandidatesAsync(embedding, request.Query, bookIds, request.Mode, cancellationToken).ConfigureAwait(false);
        var fused = Rrf.Fuse([candidates.Dense, candidates.Lexical], search.RrfK, [1.0, request.LexicalWeight ?? search.LexicalWeight]);
        // A search already restricted to one book wants that book's best passages, not a cap.
        var perBook = bookIds is { Count: 1 } ? 0 : search.MaxHitsPerBook;
        // The cap needs candidates beyond topK to fill from other books, so the unreranked pool is widened to the rerank size.
        var pool = fused.Take(request.Rerank || perBook > 0 ? Math.Max(request.TopK, search.RerankLimit) : request.TopK).ToList();
        var chunks = await backend.LoadChunksAsync(pool.Select(c => c.Id).ToList(), cancellationToken).ConfigureAwait(false);

        IEnumerable<(ChunkRecord Chunk, double Score)>? ranked = null;
        // Nothing to rerank is not a reranker that failed.
        var reranked = request.Rerank;
        if (request.Rerank && chunks.Count > 0)
        {
            // The reranker sees what the embedder saw: heading path plus content.
            var documents = chunks.Select(c => c.HeadingPath + "\n\n" + c.Content).ToList();
            try
            {
                var scores = await reranker.RerankAsync(request.Query, documents, cancellationToken).ConfigureAwait(false);
                ranked = scores.Select(s => (chunks[s.Index], s.Score)).ToList();
            }
            catch (Exception ex) when (ex is HttpRequestException or InvalidOperationException or ArgumentOutOfRangeException
                || (ex is OperationCanceledException && !cancellationToken.IsCancellationRequested)
                || ServiceOutage.Identify(ex, cancellationToken) == ServiceOutage.ModelServer)
            {
                // A restarting reranker must not turn retrieved candidates into an error; the fused order is a usable
                // answer. One that hangs ends as a timeout or an open circuit from the resilience handler, which are
                // neither HTTP errors nor cancellations.
                Log.RerankUnavailable(logger, ex);
                reranked = false;
            }
        }

        if (ranked is null)
        {
            var byId = chunks.ToDictionary(c => c.Id, StringComparer.Ordinal);
            ranked = pool.Where(p => byId.ContainsKey(p.Id)).Select(p => (byId[p.Id], p.Score));
        }

        var rankedList = ranked.ToList();
        var booksMatched = rankedList
            .GroupBy(h => h.Chunk.Book, StringComparer.OrdinalIgnoreCase)
            .Select(g => new BookMatch(g.Key, g.First().Chunk.BookTitle, g.Max(h => h.Score), g.Count()))
            .OrderByDescending(b => b.BestScore)
            .ToList();

        var hits = BookDiversity.Cap(rankedList, h => h.Chunk.Book, perBook, request.TopK)
            .Select(h => new SearchHit(
                h.Chunk.Book,
                h.Chunk.BookTitle,
                h.Chunk.Chapter,
                h.Chunk.HeadingPath,
                h.Chunk.Ordinal,
                h.Score,
                Excerpt.Around(h.Chunk.Content, request.Query, search.ExcerptChars),
                Citation.Of(h.Chunk.BookTitle, h.Chunk.ChapterNumber, h.Chunk.ChapterTitle, h.Chunk.HeadingPath),
                ReaderLink.To(search.ReaderUrl, h.Chunk.Book, h.Chunk.Chapter, h.Chunk.Ordinal)))
            .ToList();
        var confidence = !reranked || hits.Count == 0 ? null
            : hits[0].Score >= search.ConfidentScore ? SearchConfidence.High
            : hits[0].Score < search.WeakScore ? SearchConfidence.Low
            : SearchConfidence.Medium;

        var elapsedMs = Stopwatch.GetElapsedTime(started).TotalMilliseconds;
        LibraryMetrics.SearchDuration.Record(elapsedMs, new KeyValuePair<string, object?>("mode", request.Mode.ToString()), new KeyValuePair<string, object?>("rerank", request.Rerank));
        Log.Searched(logger, request.Mode, request.Rerank, candidates.Dense.Count, candidates.Lexical.Count, fused.Count, hits.Count, elapsedMs);
        return new SearchOutcome(hits, booksMatched, reranked, confidence);
    }

    private async Task<IReadOnlyList<int>?> ResolveBooksAsync(IReadOnlyList<string>? slugs, string? tag, CancellationToken cancellationToken)
    {
        List<int>? ids = null;
        if (slugs is { Count: > 0 })
        {
            ids = new List<int>(slugs.Count);
            foreach (var slug in slugs)
            {
                var id = (await BookLookup.RequireAsync(store, slug, cancellationToken).ConfigureAwait(false)).Id;
                if (!ids.Contains(id))
                {
                    ids.Add(id);
                }
            }
        }

        if (string.IsNullOrWhiteSpace(tag))
        {
            return ids;
        }

        var tagged = await store.ListBooksAsync(null, tag, cancellationToken).ConfigureAwait(false);
        if (tagged.Count == 0)
        {
            var inUse = (await store.ListBooksAsync(null, null, cancellationToken).ConfigureAwait(false)).SelectMany(b => b.Tags).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList();
            throw new UnknownTagException(tag.Trim(), inUse);
        }

        var both = ids is null ? tagged.Select(b => b.Id).ToList() : ids.Where(id => tagged.Any(b => b.Id == id)).ToList();
        return both.Count > 0 ? both : throw new ArgumentException($"None of the books given carries the tag '{tag.Trim()}'; leave out books or tag", nameof(tag));
    }

    private static partial class Log
    {
        [LoggerMessage(Level = LogLevel.Warning, Message = "Reranker unavailable; returning the fused order")]
        public static partial void RerankUnavailable(ILogger logger, Exception exception);

        [LoggerMessage(Level = LogLevel.Information, Message = "Search {Mode} rerank={Rerank}: dense {Dense}, lexical {Lexical}, fused {Fused}, hits {Hits} in {ElapsedMs:F0} ms")]
        public static partial void Searched(ILogger logger, SearchMode mode, bool rerank, int dense, int lexical, int fused, int hits, double elapsedMs);
    }
}
