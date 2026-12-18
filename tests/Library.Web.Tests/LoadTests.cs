using System.Net;
using System.Net.Http.Json;
using Library.Core.Abstractions;
using Library.Core.Model;
using Library.Web.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace Library.Web.Tests;

[Collection(SharedWeb.Name)]
public sealed class LoadTests(WebFixture web)
{
    private static readonly DateTimeOffset Start = new(2026, 1, 1, 12, 0, 0, TimeSpan.Zero);
    private static readonly Gpu Card = new(0, "GPU-1", "NVIDIA Test Card", 16_000, 4_000, 87, 61);

    [Fact]
    public async Task The_chart_gets_what_the_worker_reported_with_the_stage_of_the_running_job()
    {
        await using var shelf = await web.CreateShelfAsync();
        var jobs = shelf.Factory.Services.GetRequiredService<IIngestJobs>();
        var id = await jobs.EnqueueAsync(IngestJobKind.Add, new IngestJobPayload { Files = ["a.epub"] }, CancellationToken.None);
        await jobs.ClaimAsync(CancellationToken.None);
        await jobs.BeatAsync(id, new IngestProgress([new("a.epub", IngestBookState.Indexing)]), CancellationToken.None);
        await jobs.BeatWorkerAsync("1.0.0", starting: true, new HardwareReport(Start, [Card], 42, 64_000, 9_000), CancellationToken.None);

        LoadView? view = null;
        for (var i = 0; i < 100 && view is not { Samples.Count: > 0 }; i++)
        {
            await Task.Delay(100);
            view = await shelf.Browser.GetFromJsonAsync<LoadView>(LoadEndpoint.Path);
        }

        var sample = view!.Samples.ShouldHaveSingleItem();
        (sample.At, sample.CpuPercent, sample.MemoryTotalMb, sample.MemoryUsedMb, sample.Stage).ShouldBe((Start.ToUnixTimeMilliseconds(), 42, 64_000, 9_000, "Indexing"));
        sample.Gpus.ShouldBe([Card]);
        (await shelf.Browser.GetFromJsonAsync<LoadView>($"{LoadEndpoint.Path}?after={sample.At}"))!.Samples.ShouldBeEmpty();
        (await shelf.Browser.GetStringAsync("/status")).ShouldContain($"<load-chart data-source=\"{LoadEndpoint.Path}\" data-permanent");
    }

    /// <summary>The script of an open page must learn that the session is over, not get the sign-in page as data.</summary>
    [Fact]
    public async Task A_stranger_gets_a_401()
    {
        using var browser = web.Factory.CreateBrowser();
        using var response = await browser.GetAsync(LoadEndpoint.Path);
        response.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public void Each_reading_counts_once_and_the_old_ones_go()
    {
        using var history = new LoadHistory(web.Factory.Services, TimeProvider.System, NullLogger<LoadHistory>.Instance);
        for (var second = 0; second <= 400; second += 2)
        {
            history.Add(new HardwareReport(Start.AddSeconds(second), [], second), null);
            history.Add(new HardwareReport(Start.AddSeconds(second), [], second), null);
        }

        var samples = history.Read(0).Samples;
        samples.Count.ShouldBe(151);
        samples[0].CpuPercent.ShouldBe(100);
        samples.Select(s => s.At).ShouldBeInOrder();
        history.Read(Start.AddSeconds(396).ToUnixTimeMilliseconds()).Samples.Select(s => s.CpuPercent).ShouldBe([398, 400]);
    }

    [Theory]
    [InlineData("Working")]
    [InlineData("Working", IngestBookState.Waiting)]
    [InlineData("Reading", IngestBookState.Finished, IngestBookState.Indexing, IngestBookState.Converting)]
    [InlineData("Indexing", IngestBookState.Finished, IngestBookState.Indexing, IngestBookState.Summarising)]
    [InlineData("Summaries", IngestBookState.Finished, IngestBookState.Summarising)]
    public void The_earliest_stage_that_is_going_on_names_a_job(string stage, params IngestBookState[] states) =>
        LoadHistory.Stage(Running(IngestJobKind.Add, states)).ShouldBe(stage);

    [Fact]
    public void Removing_is_a_stage_and_no_job_is_none()
    {
        LoadHistory.Stage(Running(IngestJobKind.Remove)).ShouldBe("Removing");
        LoadHistory.Stage(null).ShouldBeNull();
    }

    private static IngestJob Running(IngestJobKind kind, params IngestBookState[] states) => new(
        1, kind, IngestJobStatus.Running, new IngestJobPayload(), Start, Start, null, Start,
        new IngestProgress(states.Select((s, i) => new IngestBookProgress($"{i}.epub", s)).ToList()), null);
}
