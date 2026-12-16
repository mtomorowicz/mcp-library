using Library.Core.Eval;
using Library.Infrastructure.Configuration;
using Library.Infrastructure.Eval;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Xunit.Abstractions;

namespace Library.Infrastructure.Tests.Eval;

/// <summary>
/// The gate the CLI's <c>eval</c> command applies, run from the test host against whichever stack the environment points at.
/// The query set lives outside the repository because it names commercial books.
/// </summary>
[Trait("Category", "Eval")]
public sealed class RetrievalQualityTests(ITestOutputHelper output)
{
    public static string QueriesPath() =>
        Path.Combine(Environment.GetEnvironmentVariable("Library__DataRoot") ?? "/data/library", "eval", "queries.json");

    [EvalFact]
    public async Task Production_mode_passes_the_retrieval_gate_over_the_audited_query_set()
    {
        var queries = EvalQuerySet.Parse(await File.ReadAllTextAsync(QueriesPath()));
        queries.Count.ShouldBeGreaterThanOrEqualTo(10);

        var configuration = new ConfigurationBuilder()
            .AddEnvironmentAliases(("PG_CONNECTION", "Library:ConnectionString"))
            .AddEnvironmentVariables()
            .Build();
        var services = new ServiceCollection();
        services.AddLogging(b => b.SetMinimumLevel(LogLevel.Warning));
        services.AddLibraryInfrastructure(configuration);
        await using var provider = services.BuildServiceProvider();

        var report = await provider.GetRequiredService<EvalRunner>().RunAsync(queries, EvalRunner.StandardModes, topK: 10, CancellationToken.None);

        var summary = EvalReportMarkdown.SummaryTable(report) + string.Join('\n', report.Gate.Checks);
        output.WriteLine(summary);
        var reportsDir = Path.Combine(Path.GetDirectoryName(QueriesPath())!, "reports");
        Directory.CreateDirectory(reportsDir);
        await File.WriteAllTextAsync(Path.Combine(reportsDir, "last-test-run.md"), EvalReportMarkdown.Render(report, allModes: false));

        report.Gate.Passed.ShouldBeTrue(summary);
    }
}
