using Dapper;
using Library.Core.Chunking;
using Library.Core.Model;
using Library.Infrastructure.Configuration;
using Library.Infrastructure.Postgres;
using Library.Infrastructure.Tests.Indexing;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Npgsql;

namespace Library.Infrastructure.Tests.Postgres;

[Collection(SharedPostgres.Name)]
public sealed class PostgresLibraryStoreTests(PostgresFixture postgres) : IAsyncLifetime
{
    private NpgsqlDataSource dataSource = null!;
    private PostgresLibraryStore store = null!;

    public Task InitializeAsync()
    {
        var builder = new NpgsqlDataSourceBuilder(postgres.ConnectionString);
        builder.UseVector();
        dataSource = builder.Build();
        new MigrationRunner(Options.Create(new LibraryOptions { ConnectionString = postgres.ConnectionString }), NullLogger<MigrationRunner>.Instance).Run();
        store = new PostgresLibraryStore(dataSource);
        return Task.CompletedTask;
    }

    public async Task DisposeAsync() => await dataSource.DisposeAsync();

    [Fact]
    public async Task Upserts_books_replaces_chapters_transactionally_and_reads_back_in_order()
    {
        var meta = new BookMetadata("store-test", "Store Test", ["A. Author"], 2024, "en", null, "x.epub", "sha-1");
        var bookId = await store.UpsertBookAsync(meta, CancellationToken.None);
        (await store.UpsertBookAsync(meta with { Title = "Store Test, 2nd" }, CancellationToken.None)).ShouldBe(bookId);

        var chapter = new Chapter(0, bookId, 1, "1 One", "store-test/01-one.md", 500, false);
        var chunks = Enumerable.Range(0, 3).Select(i => Make("store-test", 1, i, $"Text {i}")).ToList();
        await store.ReplaceChapterAsync(bookId, chapter, chunks, "english", CancellationToken.None);
        await store.ReplaceChapterAsync(bookId, new Chapter(0, bookId, 0, "Front matter", "store-test/00.md", 10, true), [], "english", CancellationToken.None);

        var book = await store.GetBookAsync("store-test", CancellationToken.None);
        book.ShouldNotBeNull();
        book.Title.ShouldBe("Store Test, 2nd");
        book.Authors.ShouldBe(["A. Author"]);
        book.IndexedAt.ShouldBeNull();

        var toc = await store.GetTocAsync("store-test", CancellationToken.None);
        toc.Select(t => (t.Ordinal, t.ChunkCount, t.Skip)).ShouldBe([(0, 0, true), (1, 3, false)]);

        var read = await store.ReadChunksAsync("store-test", 1, 1, null, CancellationToken.None);
        read.Select(c => c.Ordinal).ShouldBe([1, 2]);
        read[0].Content.ShouldBe("Text 1");
        read[0].BookTitle.ShouldBe("Store Test, 2nd");

        // Replacing with fewer chunks removes the rest; the diff view sees the new hashes.
        await store.ReplaceChapterAsync(bookId, chapter, [Make("store-test", 1, 0, "Changed")], "english", CancellationToken.None);
        var hashes = await store.GetChunkHashesAsync(bookId, CancellationToken.None);
        hashes.Count.ShouldBe(1);
        hashes[0].Chapter.ShouldBe(1);
        hashes[0].ContentSha256.ShouldBe(HeadingChunker.Sha256("Changed"));

        await store.MarkIndexedAsync(bookId, "model-x", 1, CancellationToken.None);
        var status = (await store.GetIndexStatusAsync(CancellationToken.None)).Single(s => s.Slug == "store-test");
        status.ShouldSatisfyAllConditions(
            s => s.Chapters.ShouldBe(2),
            s => s.IndexableChapters.ShouldBe(1),
            s => s.Chunks.ShouldBe(1),
            s => s.ChaptersWithoutChunks.ShouldBe(0),
            s => s.EmbedModel.ShouldBe("model-x"),
            s => s.ChunkerVersion.ShouldBe(1),
            s => s.IndexedAt.ShouldNotBeNull());

        await store.DeleteChaptersExceptAsync(bookId, [1], CancellationToken.None);
        (await store.GetTocAsync("store-test", CancellationToken.None)).Select(t => t.Ordinal).ShouldBe([1]);

        await store.DeleteChunksAsync(bookId, CancellationToken.None);
        (await store.GetChunkHashesAsync(bookId, CancellationToken.None)).ShouldBeEmpty();
        (await store.GetBookAsync("store-test", CancellationToken.None))!.EmbedModel.ShouldBeNull();
    }

    [Fact]
    public async Task Embeddings_round_trip_through_halfvec_within_half_precision()
    {
        var bookId = await store.UpsertBookAsync(new BookMetadata("vec-test", "Vectors", [], null, "en", null, "v.pdf", "sha-v"), CancellationToken.None);
        var chunk = Make("vec-test", 1, 0, "vector text");
        await store.ReplaceChapterAsync(bookId, new Chapter(0, bookId, 1, "1", "vec-test/01.md", 1, false), [chunk], "english", CancellationToken.None);

        var stored = await store.GetEmbeddingsAsync([chunk.Chunk.Id, "missing-id"], CancellationToken.None);

        stored.Count.ShouldBe(1);
        var expected = chunk.Embedding.Span;
        var actual = stored[chunk.Chunk.Id].Span;
        actual.Length.ShouldBe(1024);
        for (var i = 0; i < actual.Length; i++)
        {
            Math.Abs(actual[i] - expected[i]).ShouldBeLessThan(1e-3f);
        }
    }

    [Fact]
    public async Task Chunks_take_the_books_text_search_configuration()
    {
        var bookId = await store.UpsertBookAsync(new BookMetadata("lang-test", "Sprache", [], null, "de", null, "d.epub", "sha-de"), CancellationToken.None);
        await store.ReplaceChapterAsync(bookId, new Chapter(0, bookId, 1, "1", "lang-test/01.md", 1, false), [Make("lang-test", 1, 0, "Die Häuser sind groß")], "german", CancellationToken.None);

        await using var connection = new NpgsqlConnection(postgres.ConnectionString);
        var lang = await connection.ExecuteScalarAsync<string>("select lang::text from chunk c join chapter ch on ch.id = c.chapter_id where ch.book_id = @bookId", new { bookId });
        lang.ShouldBe("german");
    }

    [Fact]
    public async Task Lists_books_by_title_slug_or_author()
    {
        await store.UpsertBookAsync(new BookMetadata("list-alpha", "Alpha Systems", ["Grace Hopper"], 2020, "en", null, "a.epub", "sha-a"), CancellationToken.None);
        await store.UpsertBookAsync(new BookMetadata("list-beta", "Beta Patterns", ["Ada Lovelace"], 2021, "en", null, "b.epub", "sha-b"), CancellationToken.None);

        (await store.ListBooksAsync("hopper", null, CancellationToken.None)).Select(b => b.Slug).ShouldBe(["list-alpha"]);
        (await store.ListBooksAsync("patterns", null, CancellationToken.None)).Select(b => b.Slug).ShouldBe(["list-beta"]);
        (await store.ListBooksAsync(null, null, CancellationToken.None)).Count.ShouldBeGreaterThanOrEqualTo(2);
    }

    [Fact]
    public async Task Stores_the_book_entry_with_tags_and_embedding_and_filters_the_list_by_tag()
    {
        var alpha = await store.UpsertBookAsync(new BookMetadata("tag-alpha", "Tagged Alpha", [], 2020, "en", null, "a.epub", "sha-ta") { Description = "<p>Blurb &amp; more</p>" }, CancellationToken.None);
        await store.UpsertBookAsync(new BookMetadata("tag-beta", "Tagged Beta", [], 2021, "en", null, "b.epub", "sha-tb"), CancellationToken.None);

        await store.SetBookSummaryAsync(alpha, "Alpha teaches agents.", ["agents", "time-series"], FakeEmbeddingClient.Embed("alpha"), "bge-m3", CancellationToken.None);

        var book = (await store.GetBookAsync("tag-alpha", CancellationToken.None)).ShouldNotBeNull();
        book.Description.ShouldBe("<p>Blurb &amp; more</p>");
        book.Summary.ShouldBe("Alpha teaches agents.");
        book.Tags.ShouldBe(["agents", "time-series"]);
        book.SummaryEmbedModel.ShouldBe("bge-m3");
        (await store.ListBooksAsync(null, "Time-Series", CancellationToken.None)).Select(b => b.Slug).ShouldBe(["tag-alpha"]);
        (await store.ListBooksAsync(null, "mlops", CancellationToken.None)).ShouldBeEmpty();
        (await store.ListBooksAsync("tagged", null, CancellationToken.None)).Count.ShouldBe(2);

        // Re-converting the book without a description keeps the one already stored.
        await store.UpsertBookAsync(new BookMetadata("tag-alpha", "Tagged Alpha", [], 2020, "en", null, "a.epub", "sha-ta2"), CancellationToken.None);
        (await store.GetBookAsync("tag-alpha", CancellationToken.None))!.Description.ShouldBe("<p>Blurb &amp; more</p>");
    }

    private static EmbeddedChunk Make(string slug, int chapter, int ordinal, string content) =>
        new(new Chunk(HeadingChunker.ChunkId(slug, chapter, ordinal, 1), ordinal, $"Book › {chapter}", content, content, 3, HeadingChunker.Sha256(content)), FakeEmbeddingClient.Embed(content));
}
