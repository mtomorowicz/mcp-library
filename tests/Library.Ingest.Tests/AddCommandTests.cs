using Library.Core.Abstractions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Library.Ingest.Tests;

/// <summary><c>add</c> over a fake EPUB converter, so the order of the stages and the failure rules are tested without pandoc.</summary>
[Collection(SharedIngestCli.Name)]
public sealed class AddCommandTests(IngestCliFixture cli) : IAsyncLifetime
{
    private readonly string dataRoot = Directory.CreateTempSubdirectory("ingest add ").FullName;
    private readonly FakeBooks.FailingEmbeddingClient embeddings = new();
    private readonly FakeBooks.SwitchableChatClient chat = new();
    private ServiceProvider services = null!;

    private string Raw => Path.Combine(dataRoot, "raw");

    public async Task InitializeAsync()
    {
        services = IngestCliFixture.BuildServices(await cli.CreateDatabaseAsync(), dataRoot, s =>
        {
            s.RemoveAll<IConverter>();
            s.AddSingleton<IConverter, FakeBooks.OneChapterConverter>();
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
        FakeBooks.Write(Raw, "first.epub", "First Book");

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
        FakeBooks.Write(inbox, "one.epub", "Book One");
        FakeBooks.Write(inbox, "two.EPUB", "Book Two");
        await File.WriteAllTextAsync(Path.Combine(inbox, "notes.txt"), "not a book");
        FakeBooks.Write(Raw, "one.epub", "Book One");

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
        FakeBooks.Write(inbox, "new.epub", "New Book");
        FakeBooks.Write(Raw, "waiting.epub", "Waiting Book");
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
        FakeBooks.Write(Raw, "a-broken.epub", "BROKEN");
        FakeBooks.Write(Raw, "b-nameless.epub", "");
        FakeBooks.Write(Raw, "c-good.epub", "Good Book");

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
        FakeBooks.Write(inbox, "new.epub", "New Book");
        embeddings.FailFromCall = 1;

        var (exit, output) = await RunAsync("add", inbox);

        exit.ShouldBe(2, output);
        output.ShouldContain("add stopped at start: the embedding server is not available");
        Directory.Exists(Raw).ShouldBeFalse();
    }

    [Fact]
    public async Task An_embedding_server_lost_during_indexing_stops_the_run_and_the_next_run_finishes()
    {
        FakeBooks.Write(Raw, "a.epub", "Alpha Book");
        FakeBooks.Write(Raw, "b.epub", "Beta Book");
        FakeBooks.Write(Raw, "c.epub", "Gamma Book");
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
        FakeBooks.Write(Raw, "a.epub", "Alpha Book");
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

    [Fact]
    public async Task What_a_conversion_dropped_or_guessed_is_printed_under_the_book_once()
    {
        FakeBooks.Write(Raw, "plain.epub", "Plain Book");
        FakeBooks.Write(Raw, "guessed.epub", "Guessed Book");

        var (exit, output) = await RunAsync("add");

        exit.ShouldBe(0, output);
        var lines = output.ReplaceLineEndings("\n").Split('\n').ToList();
        var book = lines.FindIndex(l => l.StartsWith("Converted", StringComparison.Ordinal) && l.Contains("guessed.epub", StringComparison.Ordinal));
        lines[book + 1].Trim().ShouldBe("! " + FakeBooks.Warning);
        lines.Count(l => l.TrimStart().StartsWith('!')).ShouldBe(1);

        // The book is on the shelf as it is; the next run has nothing to say about it.
        (exit, output) = await RunAsync("add");
        exit.ShouldBe(0, output);
        output.ShouldNotContain("!");
    }
}
