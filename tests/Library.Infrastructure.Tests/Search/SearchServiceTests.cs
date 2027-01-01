using Library.Core.Abstractions;
using Library.Core.Model;
using Library.Core.Search;
using Library.Infrastructure.Configuration;
using Library.Infrastructure.Search;
using Library.Infrastructure.Tests.Indexing;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace Library.Infrastructure.Tests.Search;

public sealed class SearchServiceTests
{
    private static readonly Book Alpha = new(1, "alpha", "Alpha", [], null, "en", "sha", "bge-m3", 1, null);
    private static readonly Book Beta = new(2, "beta", "Beta", [], null, "en", "sha", "bge-m3", 1, null);

    [Fact]
    public async Task Hybrid_fuses_both_lists_reranks_the_pool_and_returns_top_k_with_excerpts()
    {
        var backend = new FakeBackend(dense: ["c1", "c2", "c3"], lexical: ["c3", "c4"]);
        var reranker = new FakeReranker(doc => doc.Contains("c4", StringComparison.Ordinal) ? 0.9 : doc.Contains("c1", StringComparison.Ordinal) ? 0.8 : 0.1);
        var service = Build(backend, reranker, out var embedder, new SearchOptions { RerankLimit = 3, ExcerptChars = 100 });

        var hits = await service.SearchAsync(new SearchRequest("what is c4", TopK: 2), CancellationToken.None);

        embedder.Calls.ShouldBe(1);
        backend.LastMode.ShouldBe(SearchMode.Hybrid);
        backend.LastBookIds.ShouldBeNull();
        // Fused order is c3 (both lists), c1, c2, c4 → pool of 3 = c3, c1, c2; c4 never reaches the reranker.
        reranker.LastDocuments.Count.ShouldBe(3);
        hits.Select(h => h.ChunkOrdinal).ShouldBe([1, 3]);
        hits[0].Score.ShouldBe(0.8);
        hits[0].Title.ShouldBe("Alpha");
        hits[0].Excerpt.Length.ShouldBeLessThanOrEqualTo(100);
        hits[0].Excerpt.ShouldEndWith(Excerpt.Ellipsis);
        // The fake chapter has a title and no number of its own, so it is cited by the title.
        hits[0].Citation.ShouldBe("Alpha, 1 › c1");
    }

    [Fact]
    public async Task Without_rerank_the_fused_order_is_returned_with_rrf_scores()
    {
        var backend = new FakeBackend(dense: ["c1", "c2"], lexical: ["c2", "c3"]);
        var reranker = new FakeReranker(_ => throw new InvalidOperationException("must not be called"));
        var service = Build(backend, reranker, out _, new SearchOptions { RrfK = 60 });

        var hits = await service.SearchAsync(new SearchRequest("q", TopK: 5, Rerank: false), CancellationToken.None);

        hits.Select(h => h.ChunkOrdinal).ShouldBe([2, 1, 3]);
        hits[0].Score.ShouldBe(1.0 / 62 + 1.0 / 61, 1e-12);
    }

    [Fact]
    public async Task Lexical_weight_comes_from_the_request_or_the_options_and_zero_leaves_the_dense_order()
    {
        var backend = new FakeBackend(dense: ["c1", "c2", "c3"], lexical: ["c3", "c9"]);
        var reranker = new FakeReranker(_ => throw new InvalidOperationException("must not be called"));

        var equal = Build(backend, reranker, out _, new SearchOptions { MaxHitsPerBook = 0 });
        (await equal.SearchAsync(new SearchRequest("q", TopK: 4, Rerank: false), CancellationToken.None)).Select(h => h.ChunkOrdinal).ShouldBe([3, 1, 2, 9]);

        var denseOnly = await equal.SearchAsync(new SearchRequest("q", TopK: 4, Rerank: false, LexicalWeight: 0), CancellationToken.None);
        denseOnly.Select(h => h.ChunkOrdinal).ShouldBe([1, 2, 3]);

        // At k = 60 a lexical first place is worth w/61; below ~0.03 it no longer lifts c3 over the dense runner-up.
        var configured = Build(backend, reranker, out _, new SearchOptions { LexicalWeight = 0.02, MaxHitsPerBook = 0 });
        (await configured.SearchAsync(new SearchRequest("q", TopK: 4, Rerank: false), CancellationToken.None)).Select(h => h.ChunkOrdinal).ShouldBe([1, 3, 2, 9]);
    }

    [Fact]
    public async Task Hits_per_book_are_capped_unless_the_search_names_a_single_book_and_every_candidate_book_is_reported()
    {
        var backend = new FakeBackend(dense: ["c1", "c2", "c3", "c4", "c5", "b1", "b2"], lexical: []);
        var reranker = new FakeReranker(_ => throw new InvalidOperationException("must not be called"));
        var service = Build(backend, reranker, out _, new SearchOptions { MaxHitsPerBook = 3 });

        var outcome = await service.SearchWithBooksAsync(new SearchRequest("q", TopK: 5, Rerank: false), CancellationToken.None);

        outcome.Hits.Select(h => h.Book + h.ChunkOrdinal).ShouldBe(["alpha1", "alpha2", "alpha3", "beta1", "beta2"]);
        outcome.BooksMatched.Select(b => (b.Slug, b.Hits)).ShouldBe([("alpha", 5), ("beta", 2)]);
        outcome.BooksMatched[0].Title.ShouldBe("Alpha");
        outcome.BooksMatched[0].BestScore.ShouldBe(1.0 / 61, 1e-12);

        var single = await service.SearchWithBooksAsync(new SearchRequest("q", TopK: 5, Books: ["alpha"], Rerank: false), CancellationToken.None);
        single.Hits.Select(h => h.ChunkOrdinal).ShouldBe([1, 2, 3, 4, 5]);
    }

    public static TheoryData<Exception> RerankerFailures => new()
    {
        new HttpRequestException("connection refused"),
        new Polly.Timeout.TimeoutRejectedException("The operation didn't complete within the allowed timeout of '00:00:10'."),
        new Polly.CircuitBreaker.BrokenCircuitException("The circuit is now open and is not allowing calls."),
        new TaskCanceledException("The request was canceled due to the configured HttpClient.Timeout"),
        new InvalidOperationException("Empty response from the rerank server"),
    };

    [Theory]
    [MemberData(nameof(RerankerFailures))]
    public async Task A_failing_or_hanging_reranker_degrades_to_the_fused_order_instead_of_failing_the_search(Exception failure)
    {
        var backend = new FakeBackend(dense: ["c1", "c2"], lexical: ["c2", "c3"]);
        var reranker = new FakeReranker(_ => throw failure);
        var service = Build(backend, reranker, out _, new SearchOptions { RrfK = 60 });

        var hits = await service.SearchAsync(new SearchRequest("q", TopK: 5), CancellationToken.None);

        hits.Select(h => h.ChunkOrdinal).ShouldBe([2, 1, 3]);
        hits[0].Score.ShouldBe(1.0 / 62 + 1.0 / 61, 1e-12);

        // The answer says that it is the fused order, and claims nothing about how good it is.
        var outcome = await service.SearchWithBooksAsync(new SearchRequest("q", TopK: 5), CancellationToken.None);
        outcome.Reranked.ShouldBeFalse();
        outcome.Confidence.ShouldBeNull();
    }

    [Theory]
    [InlineData(0.9, "high")]
    [InlineData(0.75, "high")]
    [InlineData(0.5, "medium")]
    [InlineData(0.3, "medium")]
    [InlineData(0.05, "low")]
    public async Task Confidence_comes_from_the_best_rerank_score(double best, string expected)
    {
        var backend = new FakeBackend(dense: ["c1", "c2"], lexical: []);
        var service = Build(backend, new FakeReranker(doc => doc.Contains("c1", StringComparison.Ordinal) ? best : 0.01), out _, new SearchOptions());

        var outcome = await service.SearchWithBooksAsync(new SearchRequest("q"), CancellationToken.None);

        outcome.Reranked.ShouldBeTrue();
        outcome.Confidence.ShouldBe(expected);
        outcome.Hits[0].Url.ShouldBeNull();
    }

    [Fact]
    public async Task Nothing_found_is_not_a_reranker_that_failed_and_has_no_confidence()
    {
        var service = Build(new FakeBackend(dense: [], lexical: []), new FakeReranker(_ => 1), out _, new SearchOptions());

        var outcome = await service.SearchWithBooksAsync(new SearchRequest("q"), CancellationToken.None);

        outcome.Hits.ShouldBeEmpty();
        outcome.Reranked.ShouldBeTrue();
        outcome.Confidence.ShouldBeNull();

        (await service.SearchWithBooksAsync(new SearchRequest("q", Rerank: false), CancellationToken.None)).Reranked.ShouldBeFalse();
    }

    [Theory]
    [InlineData("http://shelf.example:8322", "http://shelf.example:8322/books/alpha/1?chunk=1#hit")]
    [InlineData("https://shelf.example/library/", "https://shelf.example/library/books/alpha/1?chunk=1#hit")]
    public async Task A_hit_links_to_its_passage_in_the_web_ui_when_the_server_knows_where_that_is(string readerUrl, string expected)
    {
        var service = Build(new FakeBackend(dense: ["c1"], lexical: []), new FakeReranker(_ => 1), out _, new SearchOptions { ReaderUrl = readerUrl });

        (await service.SearchAsync(new SearchRequest("q"), CancellationToken.None))[0].Url.ShouldBe(expected);
    }

    [Fact]
    public async Task A_search_the_caller_cancelled_is_cancelled_not_answered_without_the_reranker()
    {
        using var cancelled = new CancellationTokenSource();
        var backend = new FakeBackend(dense: ["c1", "c2"], lexical: []);
        var reranker = new FakeReranker(_ =>
        {
            cancelled.Cancel();
            throw new OperationCanceledException(cancelled.Token);
        });
        var service = Build(backend, reranker, out _);

        await Should.ThrowAsync<OperationCanceledException>(() => service.SearchAsync(new SearchRequest("q", TopK: 5), cancelled.Token));
    }

    [Fact]
    public async Task Lexical_mode_skips_the_embedder_and_book_slugs_resolve_to_ids_or_fail_with_suggestions()
    {
        var backend = new FakeBackend(dense: [], lexical: ["c2"]);
        var service = Build(backend, new FakeReranker(_ => 1), out var embedder);

        var hits = await service.SearchAsync(new SearchRequest("q", Books: ["beta", "alpha"], Mode: SearchMode.Lexical), CancellationToken.None);

        embedder.Calls.ShouldBe(0);
        backend.LastBookIds.ShouldBe([2, 1]);
        backend.LastEmbedding.IsEmpty.ShouldBeTrue();
        hits.Single().Book.ShouldBe("alpha");

        var ex = await Should.ThrowAsync<UnknownBookException>(() => service.SearchAsync(new SearchRequest("q", Books: ["alfa"]), CancellationToken.None));
        ex.Suggestions.ShouldBe(["alpha", "beta"]);
        ex.Message.ShouldContain("alpha");
    }

    [Fact]
    public async Task No_candidates_means_no_hits_and_no_rerank_call()
    {
        var reranker = new FakeReranker(_ => throw new InvalidOperationException("must not be called"));
        var service = Build(new FakeBackend([], []), reranker, out _);

        (await service.SearchAsync(new SearchRequest("nothing"), CancellationToken.None)).ShouldBeEmpty();
        await Should.ThrowAsync<ArgumentException>(() => service.SearchAsync(new SearchRequest("  "), CancellationToken.None));
    }

    private static SearchService Build(FakeBackend backend, FakeReranker reranker, out FakeEmbeddingClient embedder, SearchOptions? options = null)
    {
        embedder = new FakeEmbeddingClient();
        return new SearchService(new FakeStore(), embedder, backend, reranker, Options.Create(options ?? new SearchOptions()), NullLogger<SearchService>.Instance);
    }

    private sealed class FakeBackend(IReadOnlyList<string> dense, IReadOnlyList<string> lexical) : ISearchBackend
    {
        public SearchMode LastMode { get; private set; }
        public IReadOnlyList<int>? LastBookIds { get; private set; }
        public ReadOnlyMemory<float> LastEmbedding { get; private set; }

        public Task<CandidateLists> FindCandidatesAsync(ReadOnlyMemory<float> queryEmbedding, string queryText, IReadOnlyList<int>? bookIds, SearchMode mode, CancellationToken cancellationToken)
        {
            (LastMode, LastBookIds, LastEmbedding) = (mode, bookIds, queryEmbedding);
            return Task.FromResult(new CandidateLists(mode == SearchMode.Lexical ? [] : dense, mode == SearchMode.Dense ? [] : lexical));
        }

        public Task<IReadOnlyList<ChunkRecord>> LoadChunksAsync(IReadOnlyList<string> chunkIds, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<ChunkRecord>>(chunkIds.Select(id =>
            {
                var ordinal = int.Parse(id[1..], System.Globalization.CultureInfo.InvariantCulture);
                var (slug, title) = id[0] == 'b' ? ("beta", "Beta") : ("alpha", "Alpha");
                return new ChunkRecord(id, slug, title, 1, ordinal, $"{title} › 1 › {id}", $"## {id}\n\n" + string.Join(' ', Enumerable.Repeat("text about " + id, 30)), 50, "1", null);
            }).ToList());
    }

    private sealed class FakeReranker(Func<string, double> score) : IRerankClient
    {
        public IReadOnlyList<string> LastDocuments { get; private set; } = [];

        public Task<IReadOnlyList<RerankScore>> RerankAsync(string query, IReadOnlyList<string> documents, CancellationToken cancellationToken)
        {
            LastDocuments = documents;
            return Task.FromResult<IReadOnlyList<RerankScore>>(documents.Select((d, i) => new RerankScore(i, score(d))).OrderByDescending(s => s.Score).ToList());
        }
    }

    private sealed class FakeStore : ILibraryStore
    {
        public Task<Book?> GetBookAsync(string slug, CancellationToken cancellationToken) =>
            Task.FromResult(new[] { Alpha, Beta }.FirstOrDefault(b => b.Slug == slug));

        public Task<IReadOnlyList<Book>> ListBooksAsync(string? query, string? tag, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<Book>>([Alpha, Beta]);

        public Task SetBookSummaryAsync(int bookId, string summary, IReadOnlyList<string> tags, ReadOnlyMemory<float> embedding, string embedModel, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<IReadOnlyList<TocEntry>> GetTocAsync(string slug, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<int> UpsertBookAsync(BookMetadata book, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<IReadOnlyList<ChunkHash>> GetChunkHashesAsync(int bookId, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<IReadOnlyDictionary<string, ReadOnlyMemory<float>>> GetEmbeddingsAsync(IReadOnlyList<string> ids, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task ReplaceChapterAsync(int bookId, Chapter chapter, IReadOnlyList<EmbeddedChunk> chunks, string textSearchConfig, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task DeleteChaptersExceptAsync(int bookId, IReadOnlyList<int> ordinals, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task DeleteChunksAsync(int bookId, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<bool> DeleteBookAsync(string slug, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task SetChapterNumbersAsync(int bookId, IReadOnlyDictionary<int, int?> numbers, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task MarkIndexedAsync(int bookId, string embedModel, int chunkerVersion, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<IReadOnlyList<ChunkRecord>> ReadChunksAsync(string slug, int chapter, int? fromOrdinal, int? toOrdinal, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<IReadOnlyList<BookIndexStatus>> GetIndexStatusAsync(CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<IReadOnlyList<ChapterSize>> GetChapterSizesAsync(CancellationToken cancellationToken) => throw new NotSupportedException();
    }
}
