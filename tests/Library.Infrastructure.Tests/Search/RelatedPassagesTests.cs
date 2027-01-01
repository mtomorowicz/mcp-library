using Library.Core.Chunking;
using Library.Core.Model;
using Library.Core.Search;
using Library.Infrastructure.Configuration;
using Library.Infrastructure.Postgres;
using Library.Infrastructure.Search;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Npgsql;

namespace Library.Infrastructure.Tests.Search;

[Collection(Postgres.SharedPostgres.Name)]
public sealed class RelatedPassagesTests(Postgres.PostgresFixture postgres) : IAsyncLifetime
{
    private const string Large = "related-large";
    private const string Near = "related-near";
    private const string Far = "related-far";
    private NpgsqlDataSource dataSource = null!;
    private RelatedPassages related = null!;

    public async Task InitializeAsync()
    {
        DapperTypeHandlers.Register();
        var builder = new NpgsqlDataSourceBuilder(postgres.ConnectionString);
        builder.UseVector();
        dataSource = builder.Build();
        new MigrationRunner(Options.Create(new LibraryOptions { ConnectionString = postgres.ConnectionString }), NullLogger<MigrationRunner>.Instance).Run();
        var store = new PostgresLibraryStore(dataSource);

        // One pool of candidates is five passages, and the large book alone has eight that are nearer to each other
        // than anything in another book.
        var search = Options.Create(new SearchOptions { DenseLimit = 5, LexicalLimit = 5, RerankLimit = 5, HnswEfSearch = 40, ReaderUrl = "http://shelf.test" });
        related = new RelatedPassages(store, new PostgresSearchBackend(dataSource, search), search);
        await Seed(store, Large, 8, 0.05f);
        await Seed(store, Near, 4, 0.5f);
        await Seed(store, Far, 4, 1.0f);
    }

    public async Task DisposeAsync() => await dataSource.DisposeAsync();

    [Fact]
    public async Task Other_books_are_reached_although_one_book_fills_the_pool_of_nearest_passages()
    {
        var outcome = await related.FindAsync(Large, 1, 0, 5, sameBook: true, CancellationToken.None);

        outcome.Source.ShouldSatisfyAllConditions(s => s.Book.ShouldBe(Large), s => s.ChunkOrdinal.ShouldBe(0), s => s.Citation.ShouldStartWith("Related"));
        outcome.Hits.Select(h => h.Book).ShouldBe([Large, Large, Large, Near, Near]);
        outcome.Hits.ShouldNotContain(h => h.Book == Large && h.ChunkOrdinal == 0);
        outcome.Hits.Select(h => h.Score).ShouldBe(outcome.Hits.Select(h => h.Score).OrderByDescending(s => s));
        outcome.Hits[0].Score.ShouldBeGreaterThan(0.99);
        outcome.Hits[3].Score.ShouldBeInRange(0.85, 0.93);
        outcome.Hits[3].Url.ShouldBe($"http://shelf.test/books/{Near}/1?chunk={outcome.Hits[3].ChunkOrdinal}#hit");
    }

    [Fact]
    public async Task By_default_the_passages_come_from_other_books_with_each_book_s_share_and_the_next_book_after_it()
    {
        var outcome = await related.FindAsync(Large, 1, 0, 5, sameBook: false, CancellationToken.None);

        outcome.Hits.Select(h => h.Book).ShouldBe([Near, Near, Near, Far, Far]);
    }

    [Fact]
    public async Task A_passage_that_is_not_there_is_said_to_be_missing_without_naming_a_parameter()
    {
        var missing = await Should.ThrowAsync<ArgumentException>(() => related.FindAsync(Large, 1, 99, 5, sameBook: false, CancellationToken.None));
        missing.Message.ShouldBe($"Chapter 1 of '{Large}' has no chunk 99; take book, chapter and chunkOrdinal from a search hit");

        var skipped = await Should.ThrowAsync<ArgumentException>(() => related.FindAsync(Large, 0, 0, 5, sameBook: false, CancellationToken.None));
        skipped.Message.ShouldStartWith($"Chapter 0 of '{Large}' is kept out of search");

        await Should.ThrowAsync<UnknownChapterException>(() => related.FindAsync(Large, 7, 0, 5, sameBook: false, CancellationToken.None));
    }

    private static async Task Seed(PostgresLibraryStore store, string slug, int count, float spread)
    {
        var bookId = await store.UpsertBookAsync(new BookMetadata(slug, "Related " + slug, ["An Author"], 2024, "en", null, slug + ".epub", "sha-" + slug), CancellationToken.None);
        await store.ReplaceChapterAsync(bookId, new Chapter(0, bookId, 0, "Preface", slug + "/00.md", 10, true), [], "english", CancellationToken.None);
        var chunks = Enumerable.Range(0, count).Select(i =>
        {
            var text = $"Passage {i} of {slug} about the subject.";
            var chunk = new Chunk(HeadingChunker.ChunkId(slug, 1, i, 1), i, "Related › 1 Subject", text, text, 10, HeadingChunker.Sha256(text));
            return new EmbeddedChunk(chunk, Vector(slug, i, spread));
        }).ToList();
        await store.ReplaceChapterAsync(bookId, new Chapter(0, bookId, 1, "1 Subject", slug + "/01.md", 10 * count, false), chunks, "english", CancellationToken.None);
    }

    /// <summary>One shared direction plus a direction of the passage's own: the smaller the spread, the nearer the passages of a book are to all the others.</summary>
    private static ReadOnlyMemory<float> Vector(string slug, int ordinal, float spread)
    {
        var vector = new float[1024];
        vector[1023] = 1;
        vector[(Math.Abs(string.GetHashCode(slug, StringComparison.Ordinal)) % 100 * 10) + ordinal] = spread + (ordinal * 0.001f);
        var norm = MathF.Sqrt(vector.Sum(v => v * v));
        return vector.Select(v => v / norm).ToArray();
    }
}
