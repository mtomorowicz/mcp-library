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
public sealed class IndexGeneratorTests(PostgresFixture postgres) : IAsyncLifetime
{
    private const string Alice = "alice-s-adventures-in-wonderland";
    private readonly string dataRoot = Directory.CreateTempSubdirectory("index-gen-").FullName;
    private NpgsqlDataSource dataSource = null!;
    private PostgresLibraryStore store = null!;
    private RecordingChatClient chat = null!;
    private FakeEmbeddingClient embeddings = null!;

    public async Task InitializeAsync()
    {
        var builder = new NpgsqlDataSourceBuilder(postgres.ConnectionString);
        builder.UseVector();
        dataSource = builder.Build();
        new MigrationRunner(Options.Create(new LibraryOptions { ConnectionString = postgres.ConnectionString }), NullLogger<MigrationRunner>.Instance).Run();
        DapperTypeHandlers.Register();
        store = new PostgresLibraryStore(dataSource);
        chat = new RecordingChatClient();
        embeddings = new FakeEmbeddingClient();
        CopyDirectory(Path.Combine(Fixtures.Root, "md"), Path.Combine(dataRoot, "md"));
        var indexer = new BookIndexer(
            store,
            new HeadingChunker(new ChunkingOptions(), new BgeM3TokenCounter()),
            new BatchEmbedder(new FakeEmbeddingClient()),
            Options.Create(new LibraryOptions { DataRoot = dataRoot, ConnectionString = postgres.ConnectionString }),
            Options.Create(new ModelsOptions { EmbedUrl = new Uri("http://localhost:1"), RerankUrl = new Uri("http://localhost:2") }),
            NullLogger<BookIndexer>.Instance);
        (await indexer.IndexAsync(null, force: false, CancellationToken.None)).ShouldAllBe(r => r.Error == null);
    }

    public async Task DisposeAsync()
    {
        await dataSource.DisposeAsync();
        Directory.Delete(dataRoot, recursive: true);
    }

    [Fact]
    public async Task Writes_a_summary_per_chapter_caches_by_chapter_text_and_regenerates_only_on_force()
    {
        var generator = Generator(maxInputTokens: 1000);

        var reports = await generator.GenerateAsync(null, force: false, CancellationToken.None);

        var alice = reports.Single(r => r.Slug == Alice);
        alice.Chapters.ShouldBe(12);
        alice.Generated.ShouldBe(12);
        alice.Failed.ShouldBe(0);
        alice.Entry.ShouldBe(EntrySource.Generated);
        var index = await File.ReadAllTextAsync(generator.IndexPath);
        index.ShouldStartWith("# Library\n\n<!-- generated ");
        index.ShouldContain("- " + Alice + " [agents, rag] — Entry for Alice's Adventures in Wonderland");
        index.ShouldContain("- flatland [agents, rag] — Entry for Flatland");
        index.ShouldNotContain("- ch. 1:");
        index.Split('\n').Count(l => l.StartsWith("- ", StringComparison.Ordinal)).ShouldBe(2);

        var page = await File.ReadAllTextAsync(generator.BookPagePath(Alice));
        page.ShouldStartWith("# Alice's Adventures in Wonderland — Lewis Carroll");
        page.ShouldContain("slug: `" + Alice + "` · tags: agents, rag");
        page.ShouldContain("Entry for Alice's Adventures in Wonderland");
        page.ShouldContain("- ch. 1: CHAPTER I. Down the Rabbit-Hole — Summary of CHAPTER I. Down the Rabbit-Hole.");
        page.ShouldNotContain("Second line");
        page.ShouldNotContain("Front matter");
        Directory.GetFiles(Path.Combine(dataRoot, "index", "cache"), "*.txt").Length.ShouldBe(reports.Sum(r => r.Chapters));
        Directory.GetFiles(Path.Combine(dataRoot, "index", "cache", "books"), "*.json").Length.ShouldBe(2);

        var stored = (await store.GetBookAsync(Alice, CancellationToken.None)).ShouldNotBeNull();
        stored.Summary.ShouldBe("Entry for Alice's Adventures in Wonderland — Lewis Carroll (2008).");
        stored.Tags.ShouldBe(["agents", "rag"]);
        stored.SummaryEmbedModel.ShouldBe(new ModelsOptions().EmbedModel);
        // The database is shared by the test class, so the row may already hold this entry; what matters is that a cached run adds no embedding call.
        var embedded = embeddings.TextsEmbedded;

        var (entrySystem, entryUser) = chat.Prompts.First(p => p.System.StartsWith("You catalogue", StringComparison.Ordinal) && p.User.Contains("Alice", StringComparison.Ordinal));
        entrySystem.ShouldContain("- agents: ");
        entrySystem.ShouldContain("at most 20 words");
        entryUser.ShouldStartWith("Book: Alice's Adventures in Wonderland — Lewis Carroll");
        entryUser.ShouldContain("- ch. 1: CHAPTER I. Down the Rabbit-Hole — Summary of CHAPTER I.");

        var (system, user) = chat.Prompts.First(p => p.User.Contains("Chapter 1: CHAPTER I.", StringComparison.Ordinal));
        system.ShouldContain("at most 35 words");
        user.ShouldStartWith("Book: Alice's Adventures in Wonderland by Lewis Carroll\nChapter 1: CHAPTER I. Down the Rabbit-Hole\n\nSection headings:\n- ");
        user.ShouldContain("Chapter text (truncated):");

        chat.Prompts.Clear();
        var again = await generator.GenerateAsync(null, force: false, CancellationToken.None);
        chat.Prompts.ShouldBeEmpty();
        again.Single(r => r.Slug == Alice).Cached.ShouldBe(12);
        again.Single(r => r.Slug == Alice).Entry.ShouldBe(EntrySource.Cached);
        embeddings.TextsEmbedded.ShouldBe(embedded);
        (await File.ReadAllTextAsync(generator.BookPagePath(Alice))).ShouldContain("— Summary of CHAPTER I.");

        var forced = await generator.GenerateAsync(Alice, force: true, CancellationToken.None);
        forced.Single().Slug.ShouldBe(Alice);
        forced.Single().Generated.ShouldBe(12);
        forced.Single().Entry.ShouldBe(EntrySource.Generated);
        chat.Prompts.Count.ShouldBe(13);
        (await File.ReadAllTextAsync(generator.IndexPath)).ShouldContain("- flatland [");
    }

    [Fact]
    public async Task A_chapter_the_model_cannot_summarise_is_listed_without_a_summary_and_retried_next_time()
    {
        var generator = Generator(maxInputTokens: 5000);
        chat.FailWhenUserContains = "Chapter 7: ";

        var reports = await generator.GenerateAsync(Alice, force: false, CancellationToken.None);

        var report = reports.Single();
        report.Failed.ShouldBe(1);
        report.Generated.ShouldBe(11);
        var page = await File.ReadAllTextAsync(generator.BookPagePath(Alice));
        page.ShouldContain("- ch. 7: CHAPTER VII. A Mad Tea-Party\n");
        page.ShouldContain("- ch. 8: CHAPTER VIII. The Queen’s Croquet-Ground — Summary of");

        chat.FailWhenUserContains = null;
        var retry = (await generator.GenerateAsync(Alice, force: false, CancellationToken.None)).Single();
        retry.Generated.ShouldBe(1);
        retry.Cached.ShouldBe(11);
        // The entry is built from the chapter summaries, so the completed chapter 7 changes its input and it is generated again.
        retry.Entry.ShouldBe(EntrySource.Generated);
        (await File.ReadAllTextAsync(generator.BookPagePath(Alice))).ShouldContain("- ch. 7: CHAPTER VII. A Mad Tea-Party — Summary of");
    }

    [Fact]
    public async Task A_failed_book_entry_keeps_the_stored_one_and_is_reported()
    {
        var generator = Generator(maxInputTokens: 5000);
        (await generator.GenerateAsync(Alice, force: false, CancellationToken.None)).Single().Entry.ShouldBe(EntrySource.Generated);

        // Only the book-entry prompt lists the chapters; the chapter prompts share the "Book:" line.
        chat.FailWhenUserContains = "\nChapters:\n";
        var failed = (await generator.GenerateAsync(Alice, force: true, CancellationToken.None)).Single();

        failed.Entry.ShouldBe(EntrySource.Failed);
        failed.Generated.ShouldBe(12);
        (await store.GetBookAsync(Alice, CancellationToken.None))!.Summary.ShouldStartWith("Entry for Alice");
        (await File.ReadAllTextAsync(generator.IndexPath)).ShouldContain("[agents, rag] — Entry for Alice");
    }

    [Fact]
    public async Task Generating_for_one_book_takes_the_other_books_from_the_database_without_reading_or_summarising_them()
    {
        var generator = Generator(maxInputTokens: 5000);
        await generator.GenerateAsync(null, force: false, CancellationToken.None);
        var cache = Path.Combine(dataRoot, "index", "cache");
        var flatlandPage = await File.ReadAllTextAsync(generator.BookPagePath("flatland"));

        // With the cache gone, going through Flatland again would ask the model for each of its chapters.
        foreach (var file in Directory.GetFiles(cache, "*.txt"))
        {
            File.Delete(file);
        }

        File.Delete(generator.BookPagePath("flatland"));
        chat.Prompts.Clear();
        var reports = await generator.GenerateAsync(Alice, force: false, CancellationToken.None);

        reports.Single().Slug.ShouldBe(Alice);
        chat.Prompts.ShouldAllBe(p => p.User.Contains("Alice", StringComparison.Ordinal));
        chat.Prompts.ShouldNotBeEmpty();
        File.Exists(generator.BookPagePath("flatland")).ShouldBeFalse();
        var index = await File.ReadAllTextAsync(generator.IndexPath);
        index.ShouldContain("- flatland [agents, rag] — Entry for Flatland");
        index.ShouldContain("- " + Alice + " [agents, rag] — Entry for Alice");
        index.ShouldContain("; 2 books -->");

        // A full run brings the page back unchanged.
        await generator.GenerateAsync(null, force: false, CancellationToken.None);
        (await File.ReadAllTextAsync(generator.BookPagePath("flatland"))).ShouldBe(flatlandPage);
    }

    [Theory]
    [InlineData("{ \"hash\": \"abc\", \"summ")]
    [InlineData("")]
    [InlineData("null")]
    public async Task A_cache_file_cut_short_is_ignored_and_written_again_whole(string broken)
    {
        var generator = Generator(maxInputTokens: 5000);
        (await generator.GenerateAsync(Alice, force: false, CancellationToken.None)).Single().Entry.ShouldBe(EntrySource.Generated);
        var cacheFile = Path.Combine(dataRoot, "index", "cache", "books", Alice + ".json");
        await File.WriteAllTextAsync(cacheFile, broken);

        var report = (await generator.GenerateAsync(Alice, force: false, CancellationToken.None)).Single();

        report.Entry.ShouldBe(EntrySource.Generated);
        report.Cached.ShouldBe(12);
        System.Text.Json.JsonDocument.Parse(await File.ReadAllTextAsync(cacheFile)).RootElement.GetProperty("summary").GetString().ShouldNotBeNull().ShouldStartWith("Entry for Alice");
        (await generator.GenerateAsync(Alice, force: false, CancellationToken.None)).Single().Entry.ShouldBe(EntrySource.Cached);
        Directory.GetFiles(Path.Combine(dataRoot, "index"), "*.tmp", SearchOption.AllDirectories).ShouldBeEmpty();
    }

    [Fact]
    public async Task Refuses_clearly_when_no_summary_endpoint_is_configured()
    {
        var generator = new IndexGenerator(store, chat, Embedder(),
            Options.Create(new LibraryOptions { DataRoot = dataRoot, ConnectionString = postgres.ConnectionString }),
            Options.Create(new SummaryOptions()),
            NullLogger<IndexGenerator>.Instance);

        var ex = await Should.ThrowAsync<InvalidOperationException>(() => generator.GenerateAsync(null, force: false, CancellationToken.None));
        ex.Message.ShouldContain("LITELLM_URL");
    }

    [Fact]
    public async Task After_a_model_change_the_summaries_of_a_large_shelf_are_embedded_again_in_batches()
    {
        var summarised = new List<int>();
        for (var i = 0; i < 70; i++)
        {
            var id = await store.UpsertBookAsync(new Library.Core.Model.BookMetadata($"shelf-book-{i}", $"Shelf Book {i}", ["A. Writer"], null, "en", null, $"shelf-book-{i}.epub", $"sha-{i}"), CancellationToken.None);
            await store.SetBookSummaryAsync(id, $"Summary {i}.", ["testing"], FakeEmbeddingClient.Embed("old"), "the-model-before", CancellationToken.None);
            summarised.Add(id);
        }

        try
        {
            (await Embedder().ReembedAsync(CancellationToken.None)).ShouldBe(70);

            embeddings.TextsEmbedded.ShouldBe(70);
            embeddings.LargestRequest.ShouldBeLessThanOrEqualTo(BatchEmbedder.BatchSize);
            var books = await store.ListBooksAsync(null, null, CancellationToken.None);
            books.Where(b => summarised.Contains(b.Id)).ShouldAllBe(b => b.SummaryEmbedModel == new ModelsOptions().EmbedModel);
            (await Embedder().ReembedAsync(CancellationToken.None)).ShouldBe(0);
        }
        finally
        {
            // The database is shared with the other test classes, which count the books on the shelf.
            for (var i = 0; i < 70; i++)
            {
                await store.DeleteBookAsync($"shelf-book-{i}", CancellationToken.None);
            }
        }
    }

    private BookSummaryEmbedder Embedder() => new(store, embeddings, Options.Create(new ModelsOptions()), NullLogger<BookSummaryEmbedder>.Instance);

    private IndexGenerator Generator(int maxInputTokens) => new(
        store,
        chat,
        Embedder(),
        Options.Create(new LibraryOptions { DataRoot = dataRoot, ConnectionString = postgres.ConnectionString }),
        Options.Create(new SummaryOptions { BaseUrl = new Uri("http://fake/v1/"), Model = "fake", MaxInputTokens = maxInputTokens, Concurrency = 3 }),
        NullLogger<IndexGenerator>.Instance);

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
