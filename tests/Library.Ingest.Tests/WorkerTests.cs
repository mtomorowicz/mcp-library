using Library.Core.Abstractions;
using Library.Core.Model;
using Library.Infrastructure.Pipeline;
using Library.Infrastructure.Postgres;
using Library.Infrastructure.Search;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;
using Npgsql;

namespace Library.Ingest.Tests;

[Collection(SharedIngestCli.Name)]
public sealed class WorkerTests(IngestCliFixture cli) : IAsyncLifetime
{
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(30);

    private readonly string dataRoot = Directory.CreateTempSubdirectory("ingest worker ").FullName;
    private readonly FakeBooks.OneChapterConverter converter = new();
    private readonly FakeBooks.FailingEmbeddingClient embeddings = new();
    private readonly FakeBooks.SwitchableChatClient chat = new();
    private string database = "";
    private ServiceProvider services = null!;

    private string Raw => Path.Combine(dataRoot, "raw");

    private IIngestJobs Jobs => services.GetRequiredService<IIngestJobs>();

    private IngestWorker Worker => services.GetRequiredService<IngestWorker>();

    public async Task InitializeAsync()
    {
        database = await cli.CreateDatabaseAsync();
        services = IngestCliFixture.BuildServices(database, dataRoot, s =>
        {
            s.RemoveAll<IConverter>();
            s.AddSingleton<IConverter>(converter);
            s.RemoveAll<IEmbeddingClient>();
            s.AddSingleton<IEmbeddingClient>(embeddings);
            s.RemoveAll<IChatCompletionClient>();
            s.AddSingleton<IChatCompletionClient>(chat);
            s.AddSingleton(Options.Create(new WorkerOptions { PollSeconds = 0.05, StaleAfterSeconds = 60 }));
        });
        services.GetRequiredService<MigrationRunner>().Run();
    }

    public async Task DisposeAsync()
    {
        await services.DisposeAsync();
        Directory.Delete(dataRoot, recursive: true);
    }

    [Fact]
    public async Task A_row_inserted_by_hand_ends_succeeded_and_the_book_is_searchable()
    {
        FakeBooks.Write(Raw, "by-hand.epub", "Zebra Crossing");
        FakeBooks.Write(Raw, "not-mine.epub", "Another Book");
        await ExecuteAsync("""INSERT INTO ingest_job (kind, payload) VALUES ('add', '{"files": ["by-hand.epub"]}')""");

        (await Worker.RunNextAsync(CancellationToken.None)).ShouldBeTrue();

        var job = (await Jobs.ListAsync(10, CancellationToken.None)).Single();
        job.Status.ShouldBe(IngestJobStatus.Succeeded);
        job.Report!.Error.ShouldBeNull();
        job.Report.Books.ShouldBe([new IngestBookReport("by-hand.epub", IngestOutcome.Added, "zebra-crossing")]);
        job.StartedAt.ShouldNotBeNull();
        job.FinishedAt.ShouldNotBeNull();
        var hits = await services.GetRequiredService<SearchService>().SearchAsync(new SearchRequest("zebra crossing", Mode: SearchMode.Lexical), CancellationToken.None);
        hits[0].Book.ShouldBe("zebra-crossing");
        // Only the files of the job: whatever else lies in raw/ waits for its own.
        (await IndexedAsync()).ShouldBe(["zebra-crossing"]);
    }

    [Fact]
    public async Task Jobs_are_claimed_oldest_first_and_never_twice()
    {
        var ids = new List<long>();
        for (var i = 0; i < 3; i++)
        {
            ids.Add(await Jobs.EnqueueAsync(IngestJobKind.Remove, new IngestJobPayload { Slug = "b" + i }, CancellationToken.None));
        }

        (await Jobs.ClaimAsync(CancellationToken.None))!.Id.ShouldBe(ids[0]);

        var claimed = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => Jobs.ClaimAsync(CancellationToken.None)));
        claimed.Where(j => j is not null).Select(j => j!.Id).Order().ShouldBe(ids[1..]);
    }

    [Fact]
    public async Task Only_one_job_runs_at_a_time_even_with_two_workers()
    {
        FakeBooks.Write(Raw, "a.epub", "Alpha Book");
        FakeBooks.Write(Raw, "b.epub", "Beta Book");
        var (started, gate) = PauseConversions();
        await QueueAddAsync("a.epub");
        await QueueAddAsync("b.epub");

        var first = Worker.RunNextAsync(CancellationToken.None);
        await started.Task.WaitAsync(Patience);
        (await Worker.RunNextAsync(CancellationToken.None)).ShouldBeFalse();
        (await Jobs.ListAsync(10, CancellationToken.None)).Select(j => j.Status).ShouldBe([IngestJobStatus.Queued, IngestJobStatus.Running]);

        gate.SetResult();
        (await first).ShouldBeTrue();
        (await Worker.RunNextAsync(CancellationToken.None)).ShouldBeTrue();
        (await IndexedAsync()).ShouldBe(["alpha-book", "beta-book"]);
    }

    [Fact]
    public async Task A_batch_with_a_failing_book_ends_partial_and_the_others_are_indexed()
    {
        FakeBooks.Write(Raw, "a-broken.epub", FakeBooks.Broken);
        FakeBooks.Write(Raw, "b-nameless.epub", "");
        FakeBooks.Write(Raw, "c-good.epub", "Good Book");
        FakeBooks.Write(Raw, "d-again.epub", "Good Book");
        await QueueAddAsync("a-broken.epub", "b-nameless.epub", "c-good.epub", "d-again.epub", "e-missing.epub");

        await Worker.RunNextAsync(CancellationToken.None);

        var job = (await Jobs.ListAsync(1, CancellationToken.None)).Single();
        job.Status.ShouldBe(IngestJobStatus.Partial);
        job.Report!.Books.Select(b => (b.File, b.Outcome)).ShouldBe(
        [
            ("a-broken.epub", IngestOutcome.Failed),
            ("b-nameless.epub", IngestOutcome.NeedsMetadata),
            ("c-good.epub", IngestOutcome.Added),
            ("d-again.epub", IngestOutcome.Duplicate),
            ("e-missing.epub", IngestOutcome.Failed),
        ]);
        job.Report.Books[0].Detail!.ShouldContain("not a readable book");
        job.Report.Books[3].Slug.ShouldBe("good-book");
        (await IndexedAsync()).ShouldBe(["good-book"]);
    }

    [Fact]
    public async Task A_stage_that_fails_ends_the_job_failed_and_the_next_job_finishes_the_work()
    {
        FakeBooks.Write(Raw, "a.epub", "Alpha Book");
        FakeBooks.Write(Raw, "b.epub", "Beta Book");
        // Call 1 is the probe, call 2 the first book.
        embeddings.FailFromCall = 3;
        await QueueAddAsync("a.epub", "b.epub");
        await Worker.RunNextAsync(CancellationToken.None);

        var job = (await Jobs.ListAsync(1, CancellationToken.None)).Single();
        job.Status.ShouldBe(IngestJobStatus.Failed);
        job.Report!.Error!.ShouldContain("Stopped at index: the embedding server is not available");
        job.Report.Books.Select(b => b.Outcome).ShouldBe([IngestOutcome.Added, IngestOutcome.Failed]);

        embeddings.FailFromCall = int.MaxValue;
        await QueueAddAsync("a.epub", "b.epub");
        await Worker.RunNextAsync(CancellationToken.None);
        job = (await Jobs.ListAsync(1, CancellationToken.None)).Single();
        job.Status.ShouldBe(IngestJobStatus.Succeeded);
        job.Report!.Books.Select(b => b.Outcome).ShouldBe([IngestOutcome.Unchanged, IngestOutcome.Added]);
    }

    [Fact]
    public async Task A_dead_summary_model_leaves_the_book_searchable_and_the_job_partial()
    {
        FakeBooks.Write(Raw, "a.epub", "Alpha Book");
        chat.Down = true;
        await QueueAddAsync("a.epub");

        await Worker.RunNextAsync(CancellationToken.None);

        var job = (await Jobs.ListAsync(1, CancellationToken.None)).Single();
        job.Status.ShouldBe(IngestJobStatus.Partial);
        job.Report!.Books.Single().ShouldBe(new IngestBookReport("a.epub", IngestOutcome.Added, "alpha-book", null, SummariesIncomplete: true));
        (await IndexedAsync()).ShouldBe(["alpha-book"]);
    }

    [Theory]
    [InlineData("""{}""", "names no files")]
    [InlineData("""{"files": "a.epub"}""", "names no files")]
    [InlineData("""{"files": ["../md/x"]}""", "not the name of a file in raw/")]
    [InlineData("""{"files": [".incoming"]}""", "not the name of a file in raw/")]
    [InlineData("""{"files": ["a.epub", "b.epub"], "overrides": {"title": "X"}}""", "for one file only")]
    [InlineData("""{"files": ["a.epub"], "overrides": {"slug": "../../etc"}}""", "is not a slug")]
    public async Task A_payload_that_makes_no_sense_fails_the_job_and_touches_nothing(string payload, string reason)
    {
        FakeBooks.Write(Raw, "a.epub", "Alpha Book");
        await ExecuteAsync($"INSERT INTO ingest_job (kind, payload) VALUES ('add', '{payload}')");

        await Worker.RunNextAsync(CancellationToken.None);

        var job = (await Jobs.ListAsync(1, CancellationToken.None)).Single();
        job.Status.ShouldBe(IngestJobStatus.Failed);
        job.Report!.Error!.ShouldContain(reason);
        Directory.Exists(Path.Combine(dataRoot, "md")).ShouldBeFalse();
    }

    [Fact]
    public async Task Overrides_name_a_nameless_book_and_may_not_take_the_slug_of_another()
    {
        FakeBooks.Write(Raw, "a.epub", "Alpha Book");
        FakeBooks.Write(Raw, "scan.epub", "");
        await QueueAddAsync("a.epub", "scan.epub");
        await Worker.RunNextAsync(CancellationToken.None);

        await Jobs.EnqueueAsync(IngestJobKind.Add, new IngestJobPayload { Files = ["scan.epub"], Overrides = new BookOverrides("alpha-book", "The Scan", ["A. Uthor"]), Force = true }, CancellationToken.None);
        await Worker.RunNextAsync(CancellationToken.None);
        var refused = (await Jobs.ListAsync(1, CancellationToken.None)).Single();
        refused.Report!.Error.ShouldBe("The slug 'alpha-book' belongs to 'Alpha Book'");

        await Jobs.EnqueueAsync(IngestJobKind.Add, new IngestJobPayload { Files = ["scan.epub"], Overrides = new BookOverrides("the-scan", "The Scan", ["A. Uthor"]) }, CancellationToken.None);
        await Worker.RunNextAsync(CancellationToken.None);
        (await Jobs.ListAsync(1, CancellationToken.None)).Single().Status.ShouldBe(IngestJobStatus.Succeeded);
        var book = await services.GetRequiredService<ILibraryStore>().GetBookAsync("the-scan", CancellationToken.None);
        book!.Title.ShouldBe("The Scan");
        book.Authors.ShouldBe(["A. Uthor"]);
        (await IndexedAsync()).ShouldBe(["alpha-book", "the-scan"]);
    }

    [Fact]
    public async Task A_removed_book_stays_gone_and_its_files_can_be_found_again()
    {
        FakeBooks.Write(Raw, "a.epub", "Alpha Book");
        FakeBooks.Write(Raw, "a-copy.epub", "Alpha Book");
        FakeBooks.Write(Raw, "b.epub", "Beta Book");
        (await IngestCliFixture.RunAsync(services, "add")).ExitCode.ShouldBe(0);
        (await File.ReadAllTextAsync(Path.Combine(dataRoot, "index", "INDEX.md"))).ShouldContain("- alpha-book [");

        await Jobs.EnqueueAsync(IngestJobKind.Remove, new IngestJobPayload { Slug = "alpha-book" }, CancellationToken.None);
        await Worker.RunNextAsync(CancellationToken.None);

        var job = (await Jobs.ListAsync(1, CancellationToken.None)).Single();
        job.Status.ShouldBe(IngestJobStatus.Succeeded);
        job.Report!.Books.Select(b => b.File).ShouldBe(["a-copy.epub", "a.epub"]);
        job.Report.Books.ShouldAllBe(b => b.Outcome == IngestOutcome.Removed && b.Slug == "alpha-book");
        Directory.GetFiles(Raw).Select(Path.GetFileName).ShouldBe(["b.epub"]);
        Directory.GetFiles(Path.Combine(Raw, ".removed")).Length.ShouldBe(2);
        Directory.Exists(Path.Combine(dataRoot, "md", "alpha-book")).ShouldBeFalse();
        File.Exists(Path.Combine(dataRoot, "index", "books", "alpha-book.md")).ShouldBeFalse();
        var index = await File.ReadAllTextAsync(Path.Combine(dataRoot, "index", "INDEX.md"));
        index.ShouldNotContain("alpha-book");
        index.ShouldContain("- beta-book [");
        index.ShouldContain("; 1 books -->");

        (await IngestCliFixture.RunAsync(services, "add")).ExitCode.ShouldBe(0);
        (await IndexedAsync()).ShouldBe(["beta-book"]);

        await Jobs.EnqueueAsync(IngestJobKind.Remove, new IngestJobPayload { Slug = "alpha-book" }, CancellationToken.None);
        await Worker.RunNextAsync(CancellationToken.None);
        (await Jobs.ListAsync(1, CancellationToken.None)).Single().Report!.Error.ShouldBe("'alpha-book' is not on the shelf");
    }

    [Fact]
    public async Task Commands_that_write_are_refused_while_a_job_runs_and_name_it()
    {
        FakeBooks.Write(Raw, "a.epub", "Alpha Book");
        var (started, gate) = PauseConversions();
        var id = await QueueAddAsync("a.epub");
        var running = Worker.RunNextAsync(CancellationToken.None);
        await started.Task.WaitAsync(Patience);

        foreach (var command in new[] { "add", "index", "reindex --reason chunker", "generate-index", "remove alpha-book" })
        {
            var (exit, output) = await IngestCliFixture.RunAsync(services, command.Split(' '));
            exit.ShouldBe(2, output);
            output.ShouldContain($"the ingest worker is running job {id} (add a.epub)");
        }

        // Reading needs no lock.
        (await IngestCliFixture.RunAsync(services, "status")).ExitCode.ShouldBe(0);

        gate.SetResult();
        await running;
        (await IngestCliFixture.RunAsync(services, "add")).ExitCode.ShouldBe(0);
    }

    [Fact]
    public async Task A_job_waits_while_a_command_holds_the_pipeline()
    {
        FakeBooks.Write(Raw, "a.epub", "Alpha Book");
        await QueueAddAsync("a.epub");

        await using (await services.GetRequiredService<PipelineLock>().TryAcquireAsync(CancellationToken.None))
        {
            (await Worker.RunNextAsync(CancellationToken.None)).ShouldBeFalse();
            (await Jobs.CountQueuedAsync(CancellationToken.None)).ShouldBe(1);
        }

        (await Worker.RunNextAsync(CancellationToken.None)).ShouldBeTrue();
    }

    [Fact]
    public async Task A_job_with_an_old_heartbeat_is_failed_when_the_worker_starts_and_a_fresh_one_is_left_alone()
    {
        await ExecuteAsync("""
            INSERT INTO ingest_job (kind, payload, status, started_at, heartbeat_at) VALUES
              ('add', '{"files": ["a.epub"]}', 'running', now() - interval '1 hour', now() - interval '61 seconds'),
              ('add', '{"files": ["b.epub"]}', 'running', now() - interval '1 hour', now() - interval '5 seconds')
            """);

        await RunWorkerUntilAsync(async () => (await Jobs.ListAsync(10, CancellationToken.None)).Any(j => j.Status == IngestJobStatus.Failed));

        var jobs = await Jobs.ListAsync(10, CancellationToken.None);
        jobs.Select(j => j.Status).ShouldBe([IngestJobStatus.Running, IngestJobStatus.Failed]);
        jobs[1].Report!.Error!.ShouldContain("stopped in the middle of this job");
        jobs[1].FinishedAt.ShouldNotBeNull();
    }

    [Fact]
    public async Task The_worker_command_shows_signs_of_life_and_progress_and_gives_its_job_back_when_stopped()
    {
        FakeBooks.Write(Raw, "a.epub", "Alpha Book");
        FakeBooks.Write(Raw, "b-nameless.epub", "");
        var (started, gate) = PauseConversions();
        var id = await QueueAddAsync("a.epub", "b-nameless.epub");

        IngestJob? seen = null;
        await RunWorkerUntilAsync(async () =>
        {
            await started.Task.WaitAsync(Patience);
            seen = await Jobs.GetAsync(id, CancellationToken.None);
            return seen!.Progress is not null;
        });

        seen!.Status.ShouldBe(IngestJobStatus.Running);
        seen.Progress!.Books.ShouldBe(
        [
            new IngestBookProgress("a.epub", IngestBookState.Converting),
            new IngestBookProgress("b-nameless.epub", IngestBookState.Finished, IngestOutcome.NeedsMetadata),
        ]);
        var worker = await Jobs.GetWorkerAsync(CancellationToken.None);
        worker!.HeartbeatAt.ShouldBeGreaterThan(DateTimeOffset.UtcNow.AddMinutes(-1));
        worker.Hardware!.Gpus.ShouldBe([IngestCliFixture.FakeHardwareProbe.Card]);
        worker.Hardware.At.ShouldBeGreaterThan(DateTimeOffset.UtcNow.AddMinutes(-1));
        var released = await Jobs.GetAsync(id, CancellationToken.None);
        released!.Status.ShouldBe(IngestJobStatus.Queued);
        released.StartedAt.ShouldBeNull();

        gate.SetResult();
        await RunWorkerUntilAsync(async () => (await Jobs.GetAsync(id, CancellationToken.None))!.Status == IngestJobStatus.Partial);
        (await IndexedAsync()).ShouldBe(["alpha-book"]);
    }

    [Fact]
    public async Task A_job_stops_when_the_connection_with_the_lock_is_lost()
    {
        FakeBooks.Write(Raw, "a.epub", "Alpha Book");
        var (started, _) = PauseConversions();
        var id = await QueueAddAsync("a.epub");
        var running = Worker.RunNextAsync(CancellationToken.None);
        await started.Task.WaitAsync(Patience);

        await ExecuteAsync("SELECT pg_terminate_backend(pid) FROM pg_locks WHERE locktype = 'advisory' AND database = (SELECT oid FROM pg_database WHERE datname = current_database())");

        await running.WaitAsync(Patience);
        var job = await Jobs.GetAsync(id, CancellationToken.None);
        job!.Status.ShouldBe(IngestJobStatus.Failed);
        job.Report!.Error!.ShouldContain("lost its database connection");
    }

    [Fact]
    public async Task Two_hosts_that_start_together_on_an_empty_database_both_migrate_it()
    {
        var empty = await cli.CreateDatabaseAsync();
        await using var other = IngestCliFixture.BuildServices(empty, dataRoot);
        var runner = other.GetRequiredService<MigrationRunner>();

        await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => Task.Run(runner.Run)));

        runner.Inspect().State.ShouldBe(SchemaState.Current);
    }

    private Task<long> QueueAddAsync(params string[] files) => Jobs.EnqueueAsync(IngestJobKind.Add, new IngestJobPayload { Files = files }, CancellationToken.None);

    private (TaskCompletionSource Started, TaskCompletionSource Gate) PauseConversions()
    {
        var pause = (new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously), new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously));
        converter.Pause = pause;
        return pause;
    }

    private async Task RunWorkerUntilAsync(Func<Task<bool>> condition)
    {
        using var stop = new CancellationTokenSource();
        var worker = Worker.RunAsync(stop.Token);
        var deadline = DateTime.UtcNow + Patience;
        try
        {
            while (!await condition())
            {
                DateTime.UtcNow.ShouldBeLessThan(deadline);
                await Task.Delay(20, CancellationToken.None);
            }
        }
        finally
        {
            await stop.CancelAsync();
            await worker.WaitAsync(Patience);
        }
    }

    private async Task<IReadOnlyList<string>> IndexedAsync() =>
        (await services.GetRequiredService<ILibraryStore>().GetIndexStatusAsync(CancellationToken.None))
            .Where(s => s.IndexedAt is not null).Select(s => s.Slug).Order(StringComparer.Ordinal).ToList();

    private async Task ExecuteAsync(string sql)
    {
        await using var connection = new NpgsqlConnection(database);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync();
    }

    [Fact]
    public async Task A_job_reports_what_the_conversion_dropped_or_guessed_and_still_succeeds()
    {
        FakeBooks.Write(Raw, "guessed.epub", "Guessed Book");
        FakeBooks.Write(Raw, "plain.epub", "Plain Book");
        await Jobs.EnqueueAsync(IngestJobKind.Add, new IngestJobPayload { Files = ["guessed.epub", "plain.epub"] }, CancellationToken.None);

        (await Worker.RunNextAsync(CancellationToken.None)).ShouldBeTrue();

        var job = (await Jobs.ListAsync(10, CancellationToken.None)).Single();
        job.Status.ShouldBe(IngestJobStatus.Succeeded);
        job.Report!.Books.Single(b => b.File == "guessed.epub").Warnings.ShouldBe([FakeBooks.Warning]);
        job.Report.Books.Single(b => b.File == "plain.epub").Warnings.ShouldBeNull();
    }
}
