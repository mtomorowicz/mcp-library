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

    public async Task InitializeAsync()
    {
        var builder = new NpgsqlDataSourceBuilder(postgres.ConnectionString);
        builder.UseVector();
        dataSource = builder.Build();
        new MigrationRunner(Options.Create(new LibraryOptions { ConnectionString = postgres.ConnectionString }), NullLogger<MigrationRunner>.Instance).Run();
        store = new PostgresLibraryStore(dataSource);
        chat = new RecordingChatClient();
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
        var index = await File.ReadAllTextAsync(generator.IndexPath);
        index.ShouldStartWith("# Library\n\n<!-- generated ");
        index.ShouldContain("## Alice's Adventures in Wonderland");
        index.ShouldContain("slug: `" + Alice + "`");
        index.ShouldContain("- ch. 1: CHAPTER I. Down the Rabbit-Hole — Summary of CHAPTER I. Down the Rabbit-Hole.");
        index.ShouldNotContain("Second line");
        index.ShouldNotContain("Front matter");
        index.ShouldContain("## Flatland");
        Directory.GetFiles(Path.Combine(dataRoot, "index", "cache"), "*.txt").Length.ShouldBe(reports.Sum(r => r.Chapters));

        var (system, user) = chat.Prompts.First(p => p.User.Contains("Chapter 1: CHAPTER I.", StringComparison.Ordinal));
        system.ShouldContain("at most 35 words");
        user.ShouldStartWith("Book: Alice's Adventures in Wonderland by Lewis Carroll\nChapter 1: CHAPTER I. Down the Rabbit-Hole\n\nSection headings:\n- ");
        user.ShouldContain("Chapter text (truncated):");

        chat.Prompts.Clear();
        var again = await generator.GenerateAsync(null, force: false, CancellationToken.None);
        chat.Prompts.ShouldBeEmpty();
        again.Single(r => r.Slug == Alice).Cached.ShouldBe(12);
        (await File.ReadAllTextAsync(generator.IndexPath)).ShouldContain("— Summary of CHAPTER I.");

        var forced = await generator.GenerateAsync(Alice, force: true, CancellationToken.None);
        forced.Single().Slug.ShouldBe(Alice);
        forced.Single().Generated.ShouldBe(12);
        chat.Prompts.Count.ShouldBe(12);
        (await File.ReadAllTextAsync(generator.IndexPath)).ShouldContain("## Flatland");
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
        var index = await File.ReadAllTextAsync(generator.IndexPath);
        index.ShouldContain("- ch. 7: CHAPTER VII. A Mad Tea-Party\n");
        index.ShouldContain("- ch. 8: CHAPTER VIII. The Queen’s Croquet-Ground — Summary of");

        chat.FailWhenUserContains = null;
        var retry = (await generator.GenerateAsync(Alice, force: false, CancellationToken.None)).Single();
        retry.Generated.ShouldBe(1);
        retry.Cached.ShouldBe(11);
        (await File.ReadAllTextAsync(generator.IndexPath)).ShouldContain("- ch. 7: CHAPTER VII. A Mad Tea-Party — Summary of");
    }

    [Fact]
    public async Task Refuses_clearly_when_no_summary_endpoint_is_configured()
    {
        var generator = new IndexGenerator(store, chat,
            Options.Create(new LibraryOptions { DataRoot = dataRoot, ConnectionString = postgres.ConnectionString }),
            Options.Create(new SummaryOptions()),
            NullLogger<IndexGenerator>.Instance);

        var ex = await Should.ThrowAsync<InvalidOperationException>(() => generator.GenerateAsync(null, force: false, CancellationToken.None));
        ex.Message.ShouldContain("LITELLM_URL");
    }

    private IndexGenerator Generator(int maxInputTokens) => new(
        store,
        chat,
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
