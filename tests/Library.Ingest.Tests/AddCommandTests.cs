using System.IO.Compression;
using System.Security.Cryptography;
using Library.Core.Abstractions;
using Library.Core.Model;
using Library.Infrastructure.Conversion;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Library.Ingest.Tests;

/// <summary><c>add</c> over a fake EPUB converter, so the order of the stages and the failure rules are tested without pandoc.</summary>
[Collection(SharedIngestCli.Name)]
public sealed class AddCommandTests(IngestCliFixture cli) : IAsyncLifetime
{
    private readonly string dataRoot = Directory.CreateTempSubdirectory("ingest add ").FullName;
    private readonly FailingEmbeddingClient embeddings = new();
    private readonly SwitchableChatClient chat = new();
    private ServiceProvider services = null!;

    private string Raw => Path.Combine(dataRoot, "raw");

    public async Task InitializeAsync()
    {
        services = IngestCliFixture.BuildServices(await cli.CreateDatabaseAsync(), dataRoot, s =>
        {
            s.RemoveAll<IConverter>();
            s.AddSingleton<IConverter, OneChapterConverter>();
            s.RemoveAll<IEmbeddingClient>();
            s.AddSingleton<IEmbeddingClient>(embeddings);
            s.RemoveAll<IChatCompletionClient>();
            s.AddSingleton<IChatCompletionClient>(chat);
        });
    }

    public async Task DisposeAsync()
    {
        await services.DisposeAsync();
        Directory.Delete(dataRoot, recursive: true);
    }

    [Fact]
    public async Task Without_paths_it_processes_raw_through_every_stage_in_order()
    {
        WriteBook(Raw, "first.epub", "First Book");

        var (exit, output) = await RunAsync("add");

        exit.ShouldBe(0, output);
        var stages = new[] { "Converted ", "embedded", "generated", "Wrote ", "indexed\n" }
            .Select(s => output.ReplaceLineEndings("\n").IndexOf(s, StringComparison.Ordinal)).ToList();
        stages.ShouldAllBe(i => i >= 0, output);
        stages.ShouldBeInOrder();
        (await IndexedAsync()).ShouldBe(["first-book"]);

        (exit, output) = await RunAsync("add");
        exit.ShouldBe(0, output);
        output.ShouldContain("Unchanged");
    }

    [Fact]
    public async Task Paths_are_copied_into_raw_and_present_names_are_reported()
    {
        var inbox = Path.Combine(dataRoot, "new books");
        WriteBook(inbox, "one.epub", "Book One");
        WriteBook(inbox, "two.EPUB", "Book Two");
        await File.WriteAllTextAsync(Path.Combine(inbox, "notes.txt"), "not a book");
        WriteBook(Raw, "one.epub", "Book One");

        var (exit, output) = await RunAsync("add", inbox);

        exit.ShouldBe(0, output);
        output.ShouldMatch(@"Present\s+one\.epub\s+already in raw/");
        output.ShouldMatch(@"Copied\s+two\.EPUB");
        Directory.GetFiles(Raw).Select(Path.GetFileName).Order(StringComparer.Ordinal).ShouldBe(["one.epub", "two.EPUB"]);
        (await IndexedAsync()).ShouldBe(["book-one", "book-two"]);
    }

    [Fact]
    public async Task Dry_run_plans_raw_and_the_paths_and_writes_nothing()
    {
        var inbox = Path.Combine(dataRoot, "inbox");
        WriteBook(inbox, "new.epub", "New Book");
        WriteBook(Raw, "waiting.epub", "Waiting Book");
        embeddings.FailFromCall = 1;

        var (exit, output) = await RunAsync("add", "--dry-run", inbox);

        exit.ShouldBe(0, output);
        output.ShouldContain("would convert as new-book");
        output.ShouldContain("would convert as waiting-book");
        Directory.GetFiles(Raw).Length.ShouldBe(1);
        Directory.GetDirectories(Path.Combine(dataRoot, "md")).ShouldBeEmpty();
    }

    [Fact]
    public async Task A_book_that_fails_is_listed_and_the_others_reach_the_index()
    {
        WriteBook(Raw, "a-broken.epub", "BROKEN");
        WriteBook(Raw, "b-nameless.epub", "");
        WriteBook(Raw, "c-good.epub", "Good Book");

        var (exit, output) = await RunAsync("add");

        exit.ShouldBe(1, output);
        (await IndexedAsync()).ShouldBe(["good-book"]);
        var end = output[output.LastIndexOf("Skipped until", StringComparison.Ordinal)..];
        end.ShouldContain("b-nameless.epub: no ISBN and no title");
        end.ShouldContain("a-broken.epub: not converted: InvalidDataException");
        end.ShouldNotContain("good-book");
    }

    [Fact]
    public async Task A_dead_embedding_server_stops_the_run_before_anything_is_copied()
    {
        var inbox = Path.Combine(dataRoot, "inbox");
        WriteBook(inbox, "new.epub", "New Book");
        embeddings.FailFromCall = 1;

        var (exit, output) = await RunAsync("add", inbox);

        exit.ShouldBe(2, output);
        output.ShouldContain("add stopped at start: the embedding server is not available");
        Directory.Exists(Raw).ShouldBeFalse();
    }

    [Fact]
    public async Task An_embedding_server_lost_during_indexing_stops_the_run_and_the_next_run_finishes()
    {
        WriteBook(Raw, "a.epub", "Alpha Book");
        WriteBook(Raw, "b.epub", "Beta Book");
        WriteBook(Raw, "c.epub", "Gamma Book");
        // Call 1 is the probe and call 2 the first book.
        embeddings.FailFromCall = 3;

        var (exit, output) = await RunAsync("add");

        exit.ShouldBe(2, output);
        output.ShouldContain("add stopped at index: the embedding server is not available");
        output.ShouldNotContain("not indexed:");
        embeddings.Calls.ShouldBe(3);
        (await IndexedAsync()).ShouldBe(["alpha-book"]);

        embeddings.FailFromCall = int.MaxValue;
        (exit, output) = await RunAsync("add");
        exit.ShouldBe(0, output);
        (await IndexedAsync()).ShouldBe(["alpha-book", "beta-book", "gamma-book"]);
    }

    [Fact]
    public async Task A_dead_summary_model_leaves_the_books_searchable_and_exits_non_zero()
    {
        WriteBook(Raw, "a.epub", "Alpha Book");
        chat.Down = true;

        var (exit, output) = await RunAsync("add");

        exit.ShouldBe(1, output);
        output.ShouldContain("alpha-book: summaries incomplete");
        (await IndexedAsync()).ShouldBe(["alpha-book"]);
    }

    [Fact]
    public async Task A_missing_path_or_another_kind_of_file_is_refused_before_anything_happens()
    {
        Directory.CreateDirectory(Path.Combine(dataRoot, "in box"));
        var text = Path.Combine(dataRoot, "in box", "my notes.txt");
        await File.WriteAllTextAsync(text, "x");

        var (exit, output) = await RunAsync("add", text, Path.Combine(dataRoot, "no such folder"));

        exit.ShouldBe(2);
        output.ShouldContain("my notes.txt is not an EPUB or PDF file");
        output.ShouldContain("no such folder does not exist");
        embeddings.Calls.ShouldBe(0);
        Directory.Exists(Raw).ShouldBeFalse();
    }

    private Task<(int ExitCode, string Output)> RunAsync(params string[] args) => IngestCliFixture.RunAsync(services, args);

    private async Task<IReadOnlyList<string>> IndexedAsync() =>
        (await services.GetRequiredService<ILibraryStore>().GetIndexStatusAsync(CancellationToken.None))
            .Where(s => s.IndexedAt is not null).Select(s => s.Slug).Order(StringComparer.Ordinal).ToList();

    private static void WriteBook(string directory, string file, string title)
    {
        Directory.CreateDirectory(directory);
        using var zip = ZipFile.Open(Path.Combine(directory, file), ZipArchiveMode.Create);
        WriteEntry(zip, "mimetype", "application/epub+zip");
        WriteEntry(zip, "title", title);
    }

    private static void WriteEntry(ZipArchive zip, string name, string content)
    {
        using var writer = new StreamWriter(zip.CreateEntry(name).Open());
        writer.Write(content);
    }

    private sealed class OneChapterConverter : IConverter
    {
        public BookFormat Format => BookFormat.Epub;

        public ValueTask<BookProbe> ProbeAsync(string sourcePath, CancellationToken cancellationToken)
        {
            using var zip = ZipFile.OpenRead(sourcePath);
            using var reader = new StreamReader(zip.GetEntry("title")!.Open());
            var title = reader.ReadToEnd();
            return ValueTask.FromResult(new BookProbe(title.Length == 0 ? null : title, [title + " Author"], []));
        }

        public async Task<ConversionResult> ConvertAsync(string sourcePath, string markdownRoot, BookOverrides? manual, CancellationToken cancellationToken)
        {
            var title = (await ProbeAsync(sourcePath, cancellationToken)).Title!;
            if (title == "BROKEN")
            {
                throw new InvalidDataException("not a readable book");
            }

            var directory = Directory.CreateDirectory(Path.Combine(markdownRoot, manual!.Slug!)).FullName;
            await File.WriteAllTextAsync(Path.Combine(directory, "01.md"), $"# Chapter One\n\nEverything the reader needs to know about {title}.\n", cancellationToken);
            var sha = Convert.ToHexStringLower(SHA256.HashData(await File.ReadAllBytesAsync(sourcePath, cancellationToken)));
            var manifest = new BookManifest(
                new BookMetadata(manual.Slug!, title, [title + " Author"], 2000, "en", null, Path.GetFileName(sourcePath), sha),
                BookFormat.Epub, "fake", DateTimeOffset.UtcNow, [new ConvertedChapter(1, "Chapter One", "01.md", 12, false, null)]);
            BookManifestFile.Write(directory, manifest);
            return new ConversionResult(manifest, directory);
        }
    }

    private sealed class FailingEmbeddingClient : IEmbeddingClient
    {
        private readonly IngestCliFixture.SeededEmbeddingClient inner = new();

        public int FailFromCall { get; set; } = int.MaxValue;

        public int Calls { get; private set; }

        public Task<IReadOnlyList<ReadOnlyMemory<float>>> EmbedAsync(IReadOnlyList<string> texts, CancellationToken cancellationToken) =>
            ++Calls >= FailFromCall ? throw new HttpRequestException("Connection refused") : inner.EmbedAsync(texts, cancellationToken);
    }

    private sealed class SwitchableChatClient : IChatCompletionClient
    {
        public bool Down { get; set; }

        public Task<string> CompleteAsync(string systemPrompt, string userPrompt, CancellationToken cancellationToken) =>
            Down ? throw new HttpRequestException("Connection refused")
            : Task.FromResult(systemPrompt.StartsWith("You catalogue", StringComparison.Ordinal) ? """{"summary": "An entry.", "tags": ["classic-ai"]}""" : "A summary.");
    }
}
