using System.CommandLine;
using System.Globalization;
using Library.Infrastructure.Indexing;
using Microsoft.Extensions.DependencyInjection;

namespace Library.Ingest.Commands;

internal static class GenerateIndexCommand
{
    public static Command Create(IServiceProvider services)
    {
        var bookOption = new Option<string?>("--book") { Description = "Regenerate only this book (slug); the file still covers the whole shelf" };
        var forceOption = new Option<bool>("--force") { Description = "Ignore cached summaries and ask the model again" };
        var command = new Command("generate-index", "Write index/INDEX.md (one line per book: summary and tags) and index/books/<slug>.md (chapters with one-line summaries) from the summary model, and store each book's summary, tags and embedding. Summaries are cached, so a re-run only summarises new or changed text.");
        command.Add(bookOption);
        command.Add(forceOption);
        command.SetAction(async (parseResult, cancellationToken) =>
            DatabaseGate.TryMigrate(services)
                ? await PipelineGate.RunAsync(services, "generate-index", () => RunAsync(services, parseResult.GetValue(bookOption), parseResult.GetValue(forceOption), cancellationToken), cancellationToken)
                : 2);
        return command;
    }

    private static async Task<int> RunAsync(IServiceProvider services, string? book, bool force, CancellationToken cancellationToken)
    {
        var generator = services.GetRequiredService<IndexGenerator>();
        IReadOnlyList<IndexGenerationReport> reports;
        try
        {
            reports = await generator.GenerateAsync(book, force, cancellationToken);
        }
        catch (InvalidOperationException ex)
        {
            Console.WriteLine(ex.Message);
            return 2;
        }

        if (reports.Count == 0)
        {
            Console.WriteLine(book is null ? "No indexed books; run index first" : $"No indexed book with slug '{book}'");
            return 2;
        }

        Print(reports, generator.IndexPath);
        return reports.Any(HasFailures) ? 1 : 0;
    }

    public static bool HasFailures(IndexGenerationReport report) => report.Failed > 0 || report.Entry == EntrySource.Failed;

    public static void Print(IReadOnlyList<IndexGenerationReport> reports, string indexPath)
    {
        Console.WriteLine($"{"slug",-40} {"chapters",8} {"generated",9} {"cached",6} {"failed",6}  {"entry",-9}  seconds");
        foreach (var r in reports)
        {
            Console.WriteLine(string.Format(CultureInfo.InvariantCulture, "{0,-40} {1,8} {2,9} {3,6} {4,6}  {5,-9}  {6,6:F1}", r.Slug, r.Chapters, r.Generated, r.Cached, r.Failed, r.Entry.ToString().ToLowerInvariant(), r.Elapsed.TotalSeconds));
        }

        Console.WriteLine($"Wrote {indexPath} and {reports.Count} book pages under index/books/");
    }
}
