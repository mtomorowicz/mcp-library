using System.Net;
using System.Text.RegularExpressions;
using Library.Core.Abstractions;
using Library.Core.Model;
using Library.Infrastructure.Postgres;
using Library.Web.Hosting;
using Microsoft.Extensions.DependencyInjection;

namespace Library.Web.Tests;

[Collection(SharedWeb.Name)]
public sealed partial class StatusTests(WebFixture web)
{
    [Fact]
    public async Task A_running_stack_is_shown_as_running()
    {
        await using var factory = new WebFactory(web.ConnectionString, web.DataRoot, web.Models);
        await factory.Services.GetRequiredService<IIngestJobs>().BeatWorkerAsync("9.9.9", starting: true, new HardwareReport(DateTimeOffset.UtcNow, []), CancellationToken.None);
        using var browser = await factory.SignedInAsync();

        var html = await browser.GetStringAsync("/status");

        States(html).ShouldBe(new Dictionary<string, string>
        {
            ["postgres"] = "up", ["tei-embed"] = "up", ["tei-rerank"] = "up", ["schema"] = "up", ["library-worker"] = "up",
        });
        html.ShouldContain("Everything is running.");
        html.ShouldContain("version 9.9.9");
        html.ShouldContain("<dt>Books</dt><dd>2</dd>");
    }

    [Fact]
    public async Task A_dead_model_server_is_shown_as_down_and_the_rest_as_up()
    {
        await using var factory = new WebFactory(web.ConnectionString, web.DataRoot, web.Models);
        factory.Settings["Models:RerankUrl"] = "http://127.0.0.1:9";
        using var browser = await factory.SignedInAsync();

        var html = await browser.GetStringAsync("/status");

        var states = States(html);
        states["tei-rerank"].ShouldBe("down");
        states["tei-embed"].ShouldBe("up");
        states["postgres"].ShouldBe("up");
        html.ShouldContain("Something is down.");
    }

    [Fact]
    public async Task Without_a_database_the_status_page_still_works_and_the_others_say_why_they_do_not()
    {
        await using var factory = new WebFactory("Host=127.0.0.1;Port=9;Username=x;Password=x;Database=x;Timeout=2", web.DataRoot, web.Models);
        using var browser = await factory.SignedInAsync();

        var states = States(await browser.GetStringAsync("/status"));
        states["postgres"].ShouldBe("down");
        states["schema"].ShouldBe("down");
        states["tei-embed"].ShouldBe("up");
        states["library-worker"].ShouldBe("unknown");

        using var shelf = await browser.GetAsync("/");
        shelf.StatusCode.ShouldBe(HttpStatusCode.ServiceUnavailable);
        (await shelf.Content.ReadAsStringAsync()).ShouldContain("The database is not available");
    }

    [Fact]
    public async Task The_host_waits_for_the_schema_instead_of_creating_it_and_needs_no_restart()
    {
        var empty = await web.CreateDatabaseAsync();
        await using var factory = new WebFactory(empty, web.DataRoot, web.Models);
        using var browser = await factory.SignedInAsync();

        using (var early = await browser.GetAsync("/"))
        {
            early.StatusCode.ShouldBe(HttpStatusCode.ServiceUnavailable);
            (await early.Content.ReadAsStringAsync()).ShouldContain("this release needs 006_ingest_worker_hardware");
        }

        States(await browser.GetStringAsync("/status"))["schema"].ShouldBe("down");
        factory.Services.GetRequiredService<MigrationRunner>().Inspect().Database.ShouldBeNull();

        factory.Services.GetRequiredService<MigrationRunner>().Run();
        (await browser.GetStringAsync("/")).ShouldContain("No books yet.");
        States(await browser.GetStringAsync("/status"))["schema"].ShouldBe("up");
    }

    [Fact]
    public async Task While_the_schema_is_behind_the_status_page_keeps_its_styles_scripts_and_chart()
    {
        var empty = await web.CreateDatabaseAsync();
        await using var factory = new WebFactory(empty, web.DataRoot, web.Models);
        using var browser = await factory.SignedInAsync();
        var status = await browser.GetStringAsync("/status");

        var files = Regex.Matches(status, "(?:href|src)=\"(?<path>[^\"]+\\.(?:css|js|svg))\"").Select(m => "/" + m.Groups["path"].Value.TrimStart('/')).Distinct()
            // The test host has no copy of Blazor's own script, whatever the schema.
            .Where(f => !f.StartsWith("/_framework/", StringComparison.Ordinal)).ToList();
        files.ShouldContain(f => f.EndsWith(".css", StringComparison.Ordinal));
        files.Count(f => f.EndsWith(".js", StringComparison.Ordinal)).ShouldBe(5);
        foreach (var file in files)
        {
            using var response = await browser.GetAsync(file);
            response.StatusCode.ShouldBe(HttpStatusCode.OK, file);
            response.Content.Headers.ContentType!.MediaType.ShouldNotBe("text/html", file);
        }

        // The chart asks every few seconds; it reads this host's memory, not the database.
        using var load = await browser.GetAsync(LoadEndpoint.Path);
        load.StatusCode.ShouldBe(HttpStatusCode.OK);
        (await load.Content.ReadAsStringAsync()).ShouldContain("\"samples\":[]");

        // What does need the database still says why it cannot answer.
        using var shelf = await browser.GetAsync("/");
        shelf.StatusCode.ShouldBe(HttpStatusCode.ServiceUnavailable);
        using var dies = await browser.GetAsync("/api/dies");
        dies.StatusCode.ShouldBe(HttpStatusCode.ServiceUnavailable);
    }

    [Fact]
    public async Task A_silent_worker_is_shown_as_down_and_jobs_are_counted()
    {
        var database = await web.CreateDatabaseAsync();
        await using var factory = new WebFactory(database, web.DataRoot, web.Models);
        factory.Services.GetRequiredService<MigrationRunner>().Run();
        using var browser = await factory.SignedInAsync();
        (await browser.GetStringAsync("/status")).ShouldContain("Has never started.");

        var jobs = factory.Services.GetRequiredService<IIngestJobs>();
        await jobs.BeatWorkerAsync("1.0.0", starting: true, new HardwareReport(DateTimeOffset.UtcNow, []), CancellationToken.None);
        await jobs.EnqueueAsync(IngestJobKind.Remove, new IngestJobPayload { Slug = "x" }, CancellationToken.None);
        await WebFixture.ExecuteAsync(database, "UPDATE ingest_worker SET heartbeat_at = now() - interval '5 minutes'");

        var html = await browser.GetStringAsync("/status");
        States(html)["library-worker"].ShouldBe("down");
        html.ShouldContain("5 minutes ago");
        html.ShouldContain("1 waiting");
    }

    [Fact]
    public async Task The_gpu_table_has_no_report_then_a_fresh_one_then_a_stale_one()
    {
        var database = await web.CreateDatabaseAsync();
        await using var factory = new WebFactory(database, web.DataRoot, web.Models) { Settings = { ["Web:ModelGpu"] = "gpu-22222222-2222-2222-2222-222222222222" } };
        factory.Services.GetRequiredService<MigrationRunner>().Run();
        using var browser = await factory.SignedInAsync();
        async Task<string> GpusAsync()
        {
            var html = WebUtility.HtmlDecode(await browser.GetStringAsync("/status"));
            return html[html.IndexOf("<h2>GPUs</h2>", StringComparison.Ordinal)..html.IndexOf("<h2>On the shelf</h2>", StringComparison.Ordinal)];
        }

        (await GpusAsync()).ShouldContain("No reading yet.");

        // What a worker wrote before it knew about GPUs.
        await WebFixture.ExecuteAsync(database, "INSERT INTO ingest_worker (version, started_at, heartbeat_at) VALUES ('1.0.0', now(), now())");
        (await GpusAsync()).ShouldContain("No reading yet.");

        var jobs = factory.Services.GetRequiredService<IIngestJobs>();
        Gpu[] gpus =
        [
            new(0, "GPU-11111111-1111-1111-1111-111111111111", "First card", 16303, 4121, 1, 38),
            new(1, "GPU-22222222-2222-2222-2222-222222222222", "Second card", 24576, 4091, null, null),
        ];
        await jobs.BeatWorkerAsync("1.0.0", starting: true, new HardwareReport(DateTimeOffset.UtcNow.AddSeconds(-10), gpus), CancellationToken.None);

        var fresh = await GpusAsync();
        fresh.ShouldContain("4.0 GB of 15.9 GB");
        fresh.ShouldContain("1 %");
        fresh.ShouldContain("38 °C");
        fresh.ShouldContain("4.0 GB of 24.0 GB");
        fresh.ShouldContain("unknown");
        fresh.ShouldContain("seconds ago");
        fresh.ShouldContain("for the whole card");
        fresh.ShouldNotContain("This reading is old");
        fresh.Split("search and ranking models").Length.ShouldBe(2, "only the card in the setting is marked");
        fresh.IndexOf("search and ranking models", StringComparison.Ordinal).ShouldBeGreaterThan(fresh.IndexOf("Second card", StringComparison.Ordinal));

        await jobs.BeatWorkerAsync("1.0.0", starting: false, new HardwareReport(DateTimeOffset.UtcNow.AddMinutes(-7), gpus), CancellationToken.None);
        var stale = await GpusAsync();
        stale.ShouldContain("This reading is old");
        stale.ShouldContain("7 minutes ago");
        stale.ShouldContain("First card");

        await jobs.BeatWorkerAsync("1.0.0", starting: false, new HardwareReport(DateTimeOffset.UtcNow, []), CancellationToken.None);
        (await GpusAsync()).ShouldContain("No GPU visible.");
    }

    [Fact]
    public async Task The_command_for_claude_code_names_this_host_and_keeps_the_token_folded_away()
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, "/status");
        request.Headers.Host = "shelf.example:8322";

        using var response = await web.Browser.SendAsync(request);

        var html = WebUtility.HtmlDecode(await response.Content.ReadAsStringAsync());
        html.ShouldContain("claude mcp add --transport http library http://shelf.example:8321/mcp --header \"Authorization: Bearer <LIBRARY_TOKEN>\"");
        html[..html.IndexOf("<details>", StringComparison.Ordinal)].ShouldNotContain("mcp-token-0123456789");
        html.ShouldContain("Bearer mcp-token-0123456789");
    }

    [Fact]
    public async Task The_health_check_of_the_container_is_about_the_process_only()
    {
        await using var factory = new WebFactory("Host=127.0.0.1;Port=9;Username=x;Password=x;Database=x;Timeout=2", web.DataRoot);
        using var client = factory.CreateClient();

        (await client.GetStringAsync("/healthz")).ShouldBe("Healthy");
    }

    private static Dictionary<string, string> States(string html) => Row().Matches(html).ToDictionary(m => m.Groups[1].Value, m => m.Groups[2].Value);

    [GeneratedRegex("<tr data-service=\"([^\"]+)\">.*?<span class=\"badge[^\"]*\">(\\w+)</span>", RegexOptions.Singleline)]
    private static partial Regex Row();
}
