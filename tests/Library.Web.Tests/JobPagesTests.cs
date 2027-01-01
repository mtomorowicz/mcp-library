using System.Net;
using Library.Core.Abstractions;
using Library.Core.Model;
using Library.Infrastructure.Conversion;
using Library.Infrastructure.Pipeline;
using Library.Web.Components;
using Microsoft.Extensions.DependencyInjection;

namespace Library.Web.Tests;

[Collection(SharedWeb.Name)]
public sealed class JobPagesTests(WebFixture web) : IAsyncLifetime
{
    private Shelf shelf = null!;

    private IIngestJobs Jobs => shelf.Factory.Services.GetRequiredService<IIngestJobs>();

    public async Task InitializeAsync() => shelf = await web.CreateShelfAsync();

    public Task DisposeAsync() => shelf.DisposeAsync().AsTask();

    [Fact]
    public async Task A_book_without_metadata_is_queued_again_with_what_the_form_says()
    {
        var id = await FinishedAsync(new IngestBookReport("scan.pdf", IngestOutcome.NeedsMetadata));
        var fix = $"/add/{id}/fix?file=scan.pdf";
        (await PageAsync("/add")).ShouldContain($"<a href=\"{fix}\">Fill in the details</a>");

        using var response = await PostAsync(fix, ("Input.Title", " The Scan "), ("Input.Authors", "A. Uthor, B. Writer"), ("Input.Slug", "the-scan"));

        response.StatusCode.ShouldBe(HttpStatusCode.Redirect);
        response.Headers.Location!.ToString().ShouldEndWith("/add");
        var job = (await Jobs.ListAsync(1, CancellationToken.None)).Single();
        job.Status.ShouldBe(IngestJobStatus.Queued);
        job.Payload.Files.ShouldBe(["scan.pdf"]);
        job.Payload.Force.ShouldBeFalse();
        job.Payload.Overrides!.Title.ShouldBe("The Scan");
        job.Payload.Overrides.Authors.ShouldBe(["A. Uthor", "B. Writer"]);
        job.Payload.Overrides.Slug.ShouldBe("the-scan");

        var html = await PageAsync("/add");
        html.ShouldNotContain("Fill in the details");
        html.ShouldContain("queued again");

        // The form of a page that was still open, sent a second time, and the back button.
        using var again = await WebFactory.PostFormAsync(shelf.Browser, "/add", fix, [("_handler", "fix"), ("Input.Title", "Another"), ("Input.Authors", ""), ("Input.Slug", "")]);
        again.StatusCode.ShouldBe(HttpStatusCode.Redirect);
        again.Headers.Location!.ToString().ShouldEndWith("/add");
        using var opened = await shelf.Browser.GetAsync(fix);
        opened.StatusCode.ShouldBe(HttpStatusCode.Redirect);
        (await Jobs.ListAsync(10, CancellationToken.None)).Count(j => j.Status == IngestJobStatus.Queued).ShouldBe(1);
    }

    [Fact]
    public async Task A_wrong_duplicate_is_queued_again_with_force()
    {
        var id = await FinishedAsync(new IngestBookReport("other.epub", IngestOutcome.Duplicate, "flatland"));
        var fix = $"/add/{id}/fix?file=other.epub";
        (await PageAsync(fix)).ShouldContain("looks like flatland, which is on the shelf.");

        using var response = await PostAsync(fix, ("Input.Title", ""), ("Input.Force", "true"));

        response.StatusCode.ShouldBe(HttpStatusCode.Redirect);
        var payload = (await Jobs.ListAsync(1, CancellationToken.None)).Single().Payload;
        payload.Force.ShouldBeTrue();
        payload.Overrides.ShouldBe(new BookOverrides());
    }

    [Theory]
    [InlineData("", "", "Give the book a title.")]
    [InlineData("A Title", "Not A Slug", "is not a slug")]
    [InlineData("A Title", "flatland", "The slug 'flatland' belongs to 'Flatland")]
    public async Task The_form_explains_what_is_wrong_and_keeps_what_was_typed(string title, string slug, string reason)
    {
        var id = await FinishedAsync(new IngestBookReport("scan.pdf", IngestOutcome.NeedsMetadata));

        using var response = await PostAsync($"/add/{id}/fix?file=scan.pdf", ("Input.Title", title), ("Input.Authors", "A. Uthor"), ("Input.Slug", slug));

        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        var html = WebUtility.HtmlDecode(await response.Content.ReadAsStringAsync());
        html.ShouldContain(reason);
        html.ShouldContain("value=\"A. Uthor\"");
        (await Jobs.CountQueuedAsync(CancellationToken.None)).ShouldBe(0);
    }

    [Theory]
    [InlineData("fix?file=../../db/secret")]
    [InlineData("fix?file=good.epub")]
    [InlineData("fix")]
    public async Task The_form_exists_only_for_files_that_a_job_reported(string address)
    {
        var id = await FinishedAsync(new IngestBookReport("scan.pdf", IngestOutcome.NeedsMetadata), new IngestBookReport("good.epub", IngestOutcome.Added, "good"));

        (await shelf.Browser.GetAsync($"/add/{id}/{address}")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task Removing_asks_first_and_then_a_job_takes_the_book_off_the_shelf()
    {
        (await PageAsync("/books/flatland")).ShouldContain("href=\"/books/flatland/remove\"");
        (await PageAsync("/books/flatland/remove")).ShouldContain("raw/.removed/");
        (await Jobs.ListAsync(10, CancellationToken.None)).ShouldBeEmpty();

        using (var response = await PostAsync("/books/flatland/remove"))
        {
            response.Headers.Location!.ToString().ShouldEndWith("/add");
        }

        // A second click on a page that is still open.
        (await PostAsync("/books/flatland/remove")).Dispose();
        (await Jobs.ListAsync(10, CancellationToken.None)).ShouldHaveSingleItem().Payload.Slug.ShouldBe("flatland");

        (await shelf.Factory.Services.GetRequiredService<IngestWorker>().RunNextAsync(CancellationToken.None)).ShouldBeTrue();

        var html = await PageAsync("/");
        html.ShouldNotContain("flatland");
        html.ShouldContain(WebFixture.Alice);
        (await shelf.Browser.GetAsync("/books/flatland")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await PageAsync("/add")).ShouldContain("Remove flatland");
    }

    [Fact]
    public async Task A_running_job_shows_where_each_book_is_and_a_silent_worker_is_pointed_out()
    {
        var id = await Jobs.EnqueueAsync(IngestJobKind.Add, new IngestJobPayload { Files = ["a.epub", "b.pdf"] }, CancellationToken.None);
        (await PageAsync("/add")).ShouldContain("library-worker, is not running");

        await Jobs.BeatWorkerAsync("1.0.0", starting: true, new HardwareReport(DateTimeOffset.UtcNow, []), CancellationToken.None);
        await Jobs.ClaimAsync(CancellationToken.None);
        await Jobs.BeatAsync(id, new IngestProgress([new("a.epub", IngestBookState.Indexing), new("b.pdf", IngestBookState.Converting)]), CancellationToken.None);

        var html = await PageAsync("/add");
        html.ShouldContain($"data-job=\"{id}\" data-status=\"running\"");
        html.ShouldContain("indexing…");
        html.ShouldContain("reading the book…");
        html.ShouldNotContain("is not running");
    }

    [Fact]
    public void Only_what_did_not_work_is_tried_again()
    {
        var report = new IngestReport(
        [
            new("ok.epub", IngestOutcome.Added, "ok"),
            new("bad.epub", IngestOutcome.Failed, null, "broken"),
            new("half.epub", IngestOutcome.Added, "half", null, SummariesIncomplete: true),
            new("scan.pdf", IngestOutcome.NeedsMetadata),
        ]);
        JobSteps.Retry(Job(report))!.Files.ShouldBe(["bad.epub", "half.epub"]);
        JobSteps.Retry(Job(new IngestReport([new("ok.epub", IngestOutcome.Added, "ok")]))).ShouldBeNull();
        JobSteps.Retry(Job(null)).ShouldBeNull();

        // Stopped before any book was looked at: everything.
        JobSteps.Retry(Job(new IngestReport([], "The worker stopped")))!.Files.ShouldBe(["ok.epub", "bad.epub", "half.epub", "scan.pdf"]);
    }

    [Fact]
    public async Task A_removal_that_failed_can_be_tried_again_once_and_not_after_a_later_removal_of_that_book()
    {
        var failed = await Jobs.EnqueueAsync(IngestJobKind.Remove, new IngestJobPayload { Slug = "flatland" }, CancellationToken.None);
        (await Jobs.ClaimAsync(CancellationToken.None))!.Id.ShouldBe(failed);
        await Jobs.FinishAsync(failed, new IngestReport([], "the database is not available: connection refused"), CancellationToken.None);

        var html = await PageAsync("/add");
        html.ShouldContain("Remove flatland");
        Buttons(html, failed).ShouldBe(1);

        // Somebody removes the book again, by the button or from the book's page: the old report offers nothing more.
        var again = await Jobs.EnqueueAsync(IngestJobKind.Remove, new IngestJobPayload { Slug = "flatland" }, CancellationToken.None);
        Buttons(await PageAsync("/add"), failed).ShouldBe(0);
        (await Jobs.ClaimAsync(CancellationToken.None))!.Id.ShouldBe(again);
        await Jobs.FinishAsync(again, new IngestReport([new(null, IngestOutcome.Removed, "flatland")]), CancellationToken.None);
        html = await PageAsync("/add");
        Buttons(html, failed).ShouldBe(0);
        Buttons(html, again).ShouldBe(0);

        // The removal of another book does not count.
        var all = await Jobs.ListAsync(10, CancellationToken.None);
        var other = all.Single(j => j.Id == again) with { Payload = new IngestJobPayload { Slug = "another-book" } };
        JobSteps.Retry(all.Single(j => j.Id == failed), [other]).ShouldNotBeNull().Slug.ShouldBe("flatland");

        static int Buttons(string html, long job)
        {
            var section = html[html.IndexOf($"data-job=\"{job}\"", StringComparison.Ordinal)..];
            section = section[..section.IndexOf("</section>", StringComparison.Ordinal)];
            return section.Split("Try again").Length - 1;
        }
    }

    [Fact]
    public void Files_a_newer_job_took_up_are_not_offered_again()
    {
        var failed = Job(new IngestReport([new("bad.epub", IngestOutcome.Failed, null, "broken")]));
        var retry = failed with { Id = 2, Payload = new IngestJobPayload { Files = ["bad.epub"] }, Report = null };
        var unrelated = failed with { Id = 3, Payload = new IngestJobPayload { Files = ["new.epub"] }, Report = null };

        JobSteps.Retry(failed, [failed, unrelated])!.Files.ShouldBe(["bad.epub"]);
        JobSteps.Retry(failed, [retry, failed]).ShouldBeNull();
    }

    [Fact]
    public async Task A_job_that_cannot_be_queued_says_which_service_is_down_instead_of_ending_the_page()
    {
        (await JobSteps.QueueAsync(new DownJobs(new Npgsql.NpgsqlException("Failed to connect to 127.0.0.1:5432")), IngestJobKind.Remove, new IngestJobPayload { Slug = "flatland" }, CancellationToken.None))
            .ShouldBe("Not queued: the database does not answer. Try again in a moment.");
        (await JobSteps.QueueAsync(Jobs, IngestJobKind.Remove, new IngestJobPayload { Slug = "flatland" }, CancellationToken.None)).ShouldBeNull();
        (await Jobs.ListAsync(10, CancellationToken.None)).ShouldHaveSingleItem().Payload.Slug.ShouldBe("flatland");

        // An error that is not an outage is a defect and must stay loud.
        await Should.ThrowAsync<InvalidOperationException>(() =>
            JobSteps.QueueAsync(new DownJobs(new InvalidOperationException("bug")), IngestJobKind.Remove, new IngestJobPayload { Slug = "flatland" }, CancellationToken.None));
    }

    [Fact]
    public async Task Jobs_beyond_the_newest_twenty_are_offered_and_the_page_has_a_place_to_say_it_broke()
    {
        (await PageAsync("/add")).ShouldNotContain("Show older jobs");
        for (var i = 0; i < 20; i++)
        {
            await FinishedAsync(new IngestBookReport($"book-{i}.epub", IngestOutcome.Added, $"book-{i}"));
        }

        var html = await PageAsync("/add");
        html.ShouldContain("Show older jobs");
        html.Split("data-job=").Length.ShouldBe(21);
        html.ShouldContain("id=\"blazor-error-ui\"");
    }

    [Fact]
    public async Task A_page_left_while_it_was_reading_ends_quietly()
    {
        var page = new SlowPage();
        var reading = page.Refresh();
        page.Dispose();
        page.Release.SetResult();

        await reading;
        await page.Refresh();
        page.Readings.ShouldBe(2);
    }

    private sealed class SlowPage : PollingComponent
    {
        public TaskCompletionSource Release { get; } = new();

        public int Readings { get; private set; }

        protected override TimeSpan Interval => TimeSpan.FromHours(1);

        public Task Refresh() => RefreshAsync();

        protected override async Task ReadAsync(CancellationToken cancellationToken)
        {
            Readings++;
            await Release.Task;

            // What Npgsql does with a cancelled query is not always an OperationCanceledException.
            throw cancellationToken.IsCancellationRequested ? new IOException("The connection was closed") : new InvalidOperationException("not left");
        }
    }

    private sealed class DownJobs(Exception failure) : IIngestJobs
    {
        public Task<long> EnqueueAsync(IngestJobKind kind, IngestJobPayload payload, CancellationToken cancellationToken) => Task.FromException<long>(failure);

        public Task<IngestJob?> ClaimAsync(CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task BeatAsync(long id, IngestProgress? progress, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task FinishAsync(long id, IngestReport report, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task ReleaseAsync(long id, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<IReadOnlyList<long>> FailStaleAsync(TimeSpan olderThan, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<IngestJob?> GetAsync(long id, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<IngestJob?> GetRunningAsync(CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<IReadOnlyList<IngestJob>> ListAsync(int limit, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<int> CountQueuedAsync(CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task BeatWorkerAsync(string version, bool starting, HardwareReport hardware, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<IngestWorkerStatus?> GetWorkerAsync(CancellationToken cancellationToken) => throw new NotSupportedException();
    }

    private static IngestJob Job(IngestReport? report) => new(
        1, IngestJobKind.Add, IngestJobStatus.Partial, new IngestJobPayload { Files = ["ok.epub", "bad.epub", "half.epub", "scan.pdf"] },
        DateTimeOffset.UnixEpoch, null, null, null, null, report);

    private async Task<long> FinishedAsync(params IngestBookReport[] books)
    {
        var id = await Jobs.EnqueueAsync(IngestJobKind.Add, new IngestJobPayload { Files = books.Select(b => b.File!).ToList() }, CancellationToken.None);
        (await Jobs.ClaimAsync(CancellationToken.None))!.Id.ShouldBe(id);
        await Jobs.FinishAsync(id, new IngestReport(books), CancellationToken.None);
        return id;
    }

    private async Task<string> PageAsync(string path) => WebUtility.HtmlDecode(await shelf.Browser.GetStringAsync(path));

    private Task<HttpResponseMessage> PostAsync(string page, params (string Name, string Value)[] fields) =>
        WebFactory.PostFormAsync(shelf.Browser, page, page, [("_handler", page.Contains("/fix", StringComparison.Ordinal) ? "fix" : "remove"), .. fields]);

    [Fact]
    public async Task What_a_conversion_dropped_or_guessed_is_under_the_book_in_the_job_and_on_the_book_s_page()
    {
        await FinishedAsync(
            new IngestBookReport("flatland.epub", IngestOutcome.Added, "flatland", Warnings: ["2 tables could not be kept as text.", "The book has no table of contents."]),
            new IngestBookReport("alice.epub", IngestOutcome.Added, WebFixture.Alice));

        var jobs = await PageAsync("/add");

        jobs.Split("<details class=\"notes\">").Length.ShouldBe(2);
        jobs.ShouldContain("<summary>2 conversion notes</summary>");
        jobs.ShouldContain("<li>2 tables could not be kept as text.</li>");
        jobs.ShouldContain("<li>The book has no table of contents.</li>");

        // The book's page reads book.json: a list written by the conversion, or for an older book what its chapters show.
        (await PageAsync("/books/flatland")).ShouldNotContain("conversion note");
        var manifest = Path.Combine(shelf.DataRoot, "md", "flatland", BookManifestFile.FileName);
        BookManifestFile.Write(Path.GetDirectoryName(manifest)!, BookManifestFile.Read(manifest) with { Warnings = ["1 file of the book's reading order is not in the book."] });

        var page = await PageAsync("/books/flatland");

        page.ShouldContain("<summary>1 conversion note</summary>");
        page.ShouldContain("<li>1 file of the book's reading order is not in the book.</li>");
    }
}
