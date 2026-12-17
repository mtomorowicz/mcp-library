using System.CommandLine;
using System.Globalization;
using Library.Core.Eval;
using Library.Core.Search;
using Library.Infrastructure.Configuration;
using Library.Infrastructure.Eval;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace Library.Ingest.Commands;

internal static class EvalCommand
{
    public static Command Create(IServiceProvider services)
    {
        var queriesOption = new Option<string?>("--queries") { Description = "Query set; default <data root>/eval/queries.json." };
        var reportOption = new Option<string?>("--report") { Description = "Markdown report path; default <data root>/eval/reports/<date>.md." };
        var topOption = new Option<int>("--top") { Description = "Hits per query, as the agent would receive them.", DefaultValueFactory = _ => 10 };
        var allModesOption = new Option<bool>("--all-modes") { Description = "List the grouped hits for every mode, not only the production mode." };
        var ablationsOption = new Option<bool>("--ablations") { Description = "Also score the fusion ablations: dense straight to the reranker and a down-weighted lexical list." };

        var command = new Command("eval", "Score every retrieval mode over the query set and write the audit report. Exit 1 when the gate fails.")
        {
            queriesOption, reportOption, topOption, allModesOption, ablationsOption,
        };
        command.SetAction(async (parseResult, cancellationToken) =>
        {
            var dataRoot = services.GetRequiredService<IOptions<LibraryOptions>>().Value.DataRoot;
            var queriesPath = parseResult.GetValue(queriesOption) ?? Path.Combine(dataRoot, "eval", "queries.json");
            if (!File.Exists(queriesPath))
            {
                Console.Error.WriteLine($"No query set at {queriesPath}");
                return 2;
            }

            IReadOnlyList<EvalQuery> queries;
            try
            {
                queries = EvalQuerySet.Parse(await File.ReadAllTextAsync(queriesPath, cancellationToken));
            }
            catch (FormatException ex)
            {
                Console.Error.WriteLine($"{queriesPath}: {ex.Message}");
                return 2;
            }

            if (!DatabaseGate.TryRead(services))
            {
                return 2;
            }

            EvalReport report;
            try
            {
                report = await services.GetRequiredService<EvalRunner>().RunAsync(queries, parseResult.GetValue(ablationsOption) ? EvalRunner.AblationModes : EvalRunner.StandardModes, parseResult.GetValue(topOption), cancellationToken);
            }
            catch (Exception ex) when (ex is InvalidOperationException or UnknownBookException)
            {
                Console.Error.WriteLine(ex.Message);
                return 2;
            }

            var reportPath = parseResult.GetValue(reportOption)
                ?? Path.Combine(dataRoot, "eval", "reports", report.GeneratedAt.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) + ".md");
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(reportPath))!);
            await File.WriteAllTextAsync(reportPath, EvalReportMarkdown.Render(report, parseResult.GetValue(allModesOption)), cancellationToken);

            Console.WriteLine($"{queries.Count} queries over {report.Books} books, {report.Chunks:N0} chunks ({report.EmbedModel})");
            Console.Write(EvalReportMarkdown.SummaryTable(report));
            Console.WriteLine();
            Console.WriteLine($"Gate: {(report.Gate.Passed ? "PASS" : "FAIL")}");
            foreach (var check in report.Gate.Checks)
            {
                Console.WriteLine("  " + check);
            }

            Console.WriteLine($"Wrote {reportPath}");
            return report.Gate.Passed ? 0 : 1;
        });
        return command;
    }
}
