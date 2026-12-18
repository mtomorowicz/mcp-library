using Library.Core.Model;
using Library.Infrastructure.Configuration;
using Library.Infrastructure.Postgres;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Npgsql;

namespace Library.Infrastructure.Tests.Postgres;

[Collection(SharedPostgres.Name)]
public sealed class PostgresUsageLogTests(PostgresFixture postgres) : IAsyncLifetime
{
    private NpgsqlDataSource dataSource = null!;
    private PostgresUsageLog log = null!;

    public Task InitializeAsync()
    {
        dataSource = new NpgsqlDataSourceBuilder(postgres.ConnectionString).Build();
        new MigrationRunner(Options.Create(new LibraryOptions { ConnectionString = postgres.ConnectionString }), NullLogger<MigrationRunner>.Instance).Run();
        log = new PostgresUsageLog(dataSource);
        return Task.CompletedTask;
    }

    public async Task DisposeAsync() => await dataSource.DisposeAsync();

    [Fact]
    public async Task Report_counts_calls_per_day_top_queries_searches_followed_by_a_read_and_silent_sessions()
    {
        var t0 = new DateTimeOffset(2031, 3, 10, 9, 0, 0, TimeSpan.Zero);
        var a = "client:usage-a-" + Guid.NewGuid().ToString("N")[..6];
        var b = "client:usage-b-" + Guid.NewGuid().ToString("N")[..6];
        await Record(t0, a, ToolCall.Initialize, "{}");
        await Record(t0.AddMinutes(1), a, "search_library", """{"query": "What is RRF?", "topK": 8}""", books: """[{"slug":"flatland","bestScore":0.9},{"slug":"alice","bestScore":0.4}]""", protocol: "2025-06-18");
        await Record(t0.AddMinutes(2), a, "read_section", """{"book": "flatland", "chapter": 2}""", protocol: "2025-06-18");
        await Record(t0.AddMinutes(30), a, "search_library", """{"query": "what is rrf?"}""");
        await Record(t0.AddMinutes(50), a, "read_section", """{"book": "flatland", "chapter": 3}""");
        await Record(t0.AddDays(1), b, ToolCall.Initialize, "{}");
        await Record(t0.AddDays(1).AddHours(2), b, ToolCall.Initialize, "{}");
        await Record(t0.AddDays(1).AddHours(2).AddMinutes(1), b, "list_books", "{}", protocol: "2026-07-28");
        await Record(t0.AddDays(1).AddHours(2).AddMinutes(2), b, "search_library", """{"query": "flatland dimensions"}""", books: """[{"slug":"flatland","bestScore":0.8}]""", protocol: "2026-07-28");

        var report = await log.ReportAsync(t0, TimeSpan.FromMinutes(10), includeUi: false, CancellationToken.None);

        report.Sessions.ShouldBe(3);
        report.SessionsWithoutCalls.ShouldBe(1);
        report.Searches.ShouldBe(3);
        report.SearchesFollowedByRead.ShouldBe(1);
        report.Calls.ShouldBeGreaterThanOrEqualTo(5);
        report.TopQueries.ShouldContain(q => q.Query == "what is rrf?" && q.Calls == 2);
        report.PerDay.ShouldContain(r => r.Day == new DateOnly(2031, 3, 10) && r.Tool == "search_library" && r.Calls == 2);
        report.PerDay.ShouldContain(r => r.Day == new DateOnly(2031, 3, 11) && r.Tool == "list_books" && r.Calls == 1);

        report.PerProtocol.ShouldContain(p => p.ProtocolVersion == "2025-06-18" && p.Calls == 2);
        report.PerProtocol.ShouldContain(p => p.ProtocolVersion == "2026-07-28" && p.Calls == 2);
        report.PerProtocol.ShouldContain(p => p.ProtocolVersion == "unknown" && p.Calls >= 2);

        var candidates = await log.CandidatesAsync(t0, TimeSpan.FromMinutes(10), includeUi: false, CancellationToken.None);
        var rrf = candidates.Single(c => c.Query.Equals("what is rrf?", StringComparison.OrdinalIgnoreCase));
        rrf.Calls.ShouldBe(2);
        rrf.Reads.ShouldBe([new CandidateRead("flatland", 2, 1)]);
        rrf.BooksMatched.ShouldBeEmpty("the latest call logged no books");
        var dimensions = candidates.Single(c => c.Query == "flatland dimensions");
        dimensions.Reads.ShouldBeEmpty();
        dimensions.BooksMatched.ShouldBe([new CandidateBook("flatland", 0.8)]);

        (await log.ReportAsync(t0.AddYears(1), TimeSpan.FromMinutes(10), includeUi: false, CancellationToken.None)).Calls.ShouldBe(0);
    }

    [Fact]
    public async Task Calls_of_the_web_ui_are_counted_apart_unless_they_are_asked_for()
    {
        var t0 = new DateTimeOffset(2033, 1, 1, 9, 0, 0, TimeSpan.Zero);
        await Record(t0, "client:agent", "search_library", """{"query": "asked by an agent"}""");
        await Record(t0.AddMinutes(1), "web:person", "search_library", """{"query": "asked by a person"}""", client: ToolCall.WebUi);
        await Record(t0.AddMinutes(2), "web:person", "read_section", """{"book": "flatland", "chapter": 2}""", client: ToolCall.WebUi);
        // A client that gave no name is an agent.
        await Record(t0.AddMinutes(3), "client:other", "read_section", """{"book": "flatland", "chapter": 2}""", client: null);

        var report = await log.ReportAsync(t0, TimeSpan.FromMinutes(10), includeUi: false, CancellationToken.None);
        report.Calls.ShouldBe(2);
        report.Searches.ShouldBe(1);
        report.SearchesFollowedByRead.ShouldBe(0);
        report.TopQueries.Select(q => q.Query).ShouldBe(["asked by an agent"]);
        report.PerProtocol.Sum(p => p.Calls).ShouldBe(2);
        report.Ui.ShouldBe(new UiUsage(1, 1));
        (await log.CandidatesAsync(t0, TimeSpan.FromMinutes(10), includeUi: false, CancellationToken.None)).Select(c => c.Query).ShouldBe(["asked by an agent"]);

        var all = await log.ReportAsync(t0, TimeSpan.FromMinutes(10), includeUi: true, CancellationToken.None);
        all.Calls.ShouldBe(4);
        all.SearchesFollowedByRead.ShouldBe(1);
        all.Ui.ShouldBe(new UiUsage(1, 1));
        (await log.CandidatesAsync(t0, TimeSpan.FromMinutes(10), includeUi: true, CancellationToken.None)).Count.ShouldBe(2);
    }

    private Task Record(DateTimeOffset at, string session, string tool, string arguments, string? books = null, string? protocol = null, string? client = "test") =>
        log.RecordAsync(new ToolCall(at, session, client, "1", tool, arguments, tool == ToolCall.Initialize ? null : 100, books, 12, false, protocol), CancellationToken.None);
}
