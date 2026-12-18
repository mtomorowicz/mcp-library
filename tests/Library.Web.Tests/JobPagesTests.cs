using System.Net;
using Library.Core.Abstractions;
using Library.Core.Model;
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
}
