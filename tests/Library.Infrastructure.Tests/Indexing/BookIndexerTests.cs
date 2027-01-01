using Library.Core.Chunking;
using Library.Core.Tokenization;
using Library.Infrastructure.Configuration;
using Library.Infrastructure.Indexing;
using Library.Infrastructure.Postgres;
using Library.Infrastructure.Tests.Conversion;
using Library.Infrastructure.Tests.Postgres;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Npgsql;

namespace Library.Infrastructure.Tests.Indexing;

[Collection(SharedPostgres.Name)]
public sealed class BookIndexerTests(PostgresFixture postgres) : IAsyncLifetime
{
    private readonly string dataRoot = Directory.CreateTempSubdirectory("index-test-").FullName;
    private NpgsqlDataSource dataSource = null!;
    private PostgresLibraryStore store = null!;
    private FakeEmbeddingClient embedder = null!;

    public Task InitializeAsync()
    {
        var builder = new NpgsqlDataSourceBuilder(postgres.ConnectionString);
        builder.UseVector();
        dataSource = builder.Build();
        new MigrationRunner(Options.Create(new LibraryOptions { ConnectionString = postgres.ConnectionString }), NullLogger<MigrationRunner>.Instance).Run();
        store = new PostgresLibraryStore(dataSource);
        embedder = new FakeEmbeddingClient();
        CopyDirectory(Path.Combine(Fixtures.Root, "md"), Path.Combine(dataRoot, "md"));
        return Task.CompletedTask;
    }

    public async Task DisposeAsync()
    {
        await dataSource.DisposeAsync();
        Directory.Delete(dataRoot, recursive: true);
    }

    [Fact]
    public async Task Indexes_fixture_books_then_embeds_nothing_on_rerun_and_only_the_edited_chapter_after_a_change()
    {
        var indexer = Indexer("BAAI/bge-m3");

        var first = await indexer.IndexAsync(null, force: false, CancellationToken.None);
        first.Select(r => r.Slug).ShouldBe(["alice-s-adventures-in-wonderland", "flatland"]);
        var alice = first[0];
        alice.Chapters.ShouldBe(14);
        alice.Chunks.ShouldBeGreaterThan(30);
        alice.Embedded.ShouldBe(alice.Chunks);
        alice.Unchanged.ShouldBe(0);
        embedder.TextsEmbedded.ShouldBe(first.Sum(r => r.Embedded));
        embedder.Calls.ShouldBeGreaterThanOrEqualTo((int)Math.Ceiling(alice.Chunks / 32.0));

        var toc = await store.GetTocAsync("alice-s-adventures-in-wonderland", CancellationToken.None);
        toc.Count.ShouldBe(14);
        toc[0].Skip.ShouldBeTrue();
        toc[0].ChunkCount.ShouldBe(0);
        toc.Skip(1).Take(12).ShouldAllBe(t => t.ChunkCount > 0);
        toc[13].ShouldSatisfyAllConditions(t => t.Skip.ShouldBeTrue(), t => t.ChunkCount.ShouldBe(0));
        var status = (await store.GetIndexStatusAsync(CancellationToken.None)).Single(s => s.Slug == "alice-s-adventures-in-wonderland");
        status.ChaptersWithoutChunks.ShouldBe(0);
        status.EmbedModel.ShouldBe("BAAI/bge-m3");

        var sizes = await store.GetChapterSizesAsync(CancellationToken.None);
        sizes.Select(c => c.Slug).Distinct().ShouldBe((await store.ListBooksAsync(null, null, CancellationToken.None)).Select(b => b.Slug));
        sizes.Where(c => c.Slug == "alice-s-adventures-in-wonderland").Select(c => (c.Ordinal, c.Tokens, c.Skip)).ShouldBe(toc.Select(t => (t.Ordinal, t.Tokens, t.Skip)));

        // The book's own chapter numbers, apart from the ordinals; Flatland calls its chapters sections, so it has none.
        toc.Select(t => t.Number).ShouldBe([null, 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, null]);
        (await store.GetTocAsync("flatland", CancellationToken.None)).ShouldAllBe(t => t.Number == null);
        var passage = (await store.ReadChunksAsync("alice-s-adventures-in-wonderland", 7, 0, 0, CancellationToken.None)).Single();
        (passage.ChapterNumber, passage.ChapterTitle).ShouldBe((7, "CHAPTER VII. A Mad Tea-Party"));

        // A shelf indexed before the column existed has no numbers: the next run fills them and embeds nothing.
        await using (var command = dataSource.CreateCommand("UPDATE chapter SET number = NULL"))
        {
            await command.ExecuteNonQueryAsync();
        }

        var before = embedder.TextsEmbedded;
        var second = await indexer.IndexAsync(null, force: false, CancellationToken.None);
        second.Sum(r => r.Embedded).ShouldBe(0);
        second[0].Unchanged.ShouldBe(alice.Chunks);
        embedder.TextsEmbedded.ShouldBe(before);
        (await store.GetTocAsync("alice-s-adventures-in-wonderland", CancellationToken.None)).Select(t => t.Number).ShouldBe(toc.Select(t => t.Number));

        // Edit one paragraph of chapter 2: only the chunks whose text changed are embedded again, ids stay.
        var chapterTwo = Path.Combine(dataRoot, "md", "alice-s-adventures-in-wonderland", "02-chapter-ii-the-pool-of-tears.md");
        var text = await File.ReadAllTextAsync(chapterTwo);
        await File.WriteAllTextAsync(chapterTwo, text.Replace("Alice", "Alicia", StringComparison.Ordinal));
        var third = await indexer.IndexAsync("alice-s-adventures-in-wonderland", force: false, CancellationToken.None);
        third.Single().Embedded.ShouldBeGreaterThan(0);
        third.Single().Embedded.ShouldBeLessThan(alice.Chunks);
        third.Single().Chunks.ShouldBe(alice.Chunks);

        // A different embedding model invalidates every vector even though ids and hashes match.
        var fourth = await Indexer("other/model").IndexAsync("flatland", force: false, CancellationToken.None);
        fourth.Single().Embedded.ShouldBe(fourth.Single().Chunks);
        (await store.GetBookAsync("flatland", CancellationToken.None))!.EmbedModel.ShouldBe("other/model");

        // A corrected language in book.json relabels the chunks' text-search configuration without embedding anything.
        var manifestPath = Path.Combine(dataRoot, "md", "flatland", "book.json");
        await File.WriteAllTextAsync(manifestPath, (await File.ReadAllTextAsync(manifestPath)).Replace("\"language\": \"en\"", "\"language\": \"de\"", StringComparison.Ordinal));
        before = embedder.TextsEmbedded;
        var fifth = await Indexer("other/model").IndexAsync("flatland", force: false, CancellationToken.None);
        fifth.Single().Embedded.ShouldBe(0);
        embedder.TextsEmbedded.ShouldBe(before);
        (await store.GetChunkHashesAsync((await store.GetBookAsync("flatland", CancellationToken.None))!.Id, CancellationToken.None))
            .ShouldAllBe(h => h.TextSearchConfig == "german");
    }

    [Fact]
    public async Task A_book_with_a_missing_chapter_file_fails_alone_and_the_others_are_still_indexed()
    {
        var broken = Path.Combine(dataRoot, "md", "broken");
        CopyDirectory(Path.Combine(dataRoot, "md", "flatland"), broken);
        var manifestPath = Path.Combine(broken, "book.json");
        await File.WriteAllTextAsync(manifestPath, (await File.ReadAllTextAsync(manifestPath)).Replace("\"slug\": \"flatland\"", "\"slug\": \"broken\"", StringComparison.Ordinal));
        File.Delete(Directory.GetFiles(broken, "02-*.md").Single());

        var reports = await Indexer("bge-m3").IndexAsync(null, force: false, CancellationToken.None);

        var failed = reports.Single(r => r.Slug == "broken");
        failed.Error.ShouldNotBeNull();
        failed.Error.ShouldContain("FileNotFoundException");
        reports.Where(r => r.Slug != "broken").ShouldAllBe(r => r.Error == null && r.Chunks > 0);
        (await store.GetBookAsync("flatland", CancellationToken.None))!.IndexedAt.ShouldNotBeNull();
    }

    private BookIndexer Indexer(string model)
    {
        var tokens = new BgeM3TokenCounter();
        return new BookIndexer(
            store,
            new HeadingChunker(new ChunkingOptions(), tokens),
            new BatchEmbedder(embedder),
            Options.Create(new LibraryOptions { DataRoot = dataRoot, ConnectionString = postgres.ConnectionString }),
            Options.Create(new ModelsOptions { EmbedModel = model, EmbedUrl = new Uri("http://localhost:1"), RerankUrl = new Uri("http://localhost:2") }),
            NullLogger<BookIndexer>.Instance);
    }

    private static void CopyDirectory(string source, string target)
    {
        Directory.CreateDirectory(target);
        foreach (var file in Directory.GetFiles(source))
        {
            File.Copy(file, Path.Combine(target, Path.GetFileName(file)));
        }

        foreach (var directory in Directory.GetDirectories(source))
        {
            CopyDirectory(directory, Path.Combine(target, Path.GetFileName(directory)));
        }
    }
}
