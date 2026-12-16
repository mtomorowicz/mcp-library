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
        var command = new Command("generate-index", "Write index/INDEX.md: every indexed book, its chapters and a one-line summary per chapter from the summary model. Summaries are cached by chapter text, so a re-run only summarises new or changed chapters.");
        command.Add(bookOption);
        command.Add(forceOption);
        command.SetAction(async (parseResult, cancellationToken) =>
            await RunAsync(services, parseResult.GetValue(bookOption), parseResult.GetValue(forceOption), cancellationToken));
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

        Console.WriteLine($"{"slug",-40} {"chapters",8} {"generated",9} {"cached",6} {"failed",6}  seconds");
        foreach (var r in reports)
        {
            Console.WriteLine(string.Format(CultureInfo.InvariantCulture, "{0,-40} {1,8} {2,9} {3,6} {4,6}  {5,6:F1}", r.Slug, r.Chapters, r.Generated, r.Cached, r.Failed, r.Elapsed.TotalSeconds));
        }

        Console.WriteLine($"Wrote {generator.IndexPath}");
        return reports.Any(r => r.Failed > 0) ? 1 : 0;
    }
}
