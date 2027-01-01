using System.CommandLine;
using System.Globalization;
using Library.Infrastructure;
using Library.Infrastructure.Indexing;
using Microsoft.Extensions.DependencyInjection;

namespace Library.Ingest.Commands;

internal static class IndexCommand
{
    public static Command Create(IServiceProvider services)
    {
        var bookOption = new Option<string?>("--book") { Description = "Only this book (slug)" };
        var forceOption = new Option<bool>("--force") { Description = "Drop stored chunks first and embed everything again" };
        var command = new Command("index", "Chunk and embed converted books into Postgres. Only new or changed text is embedded; re-running on an unchanged library does nothing.");
        command.Add(bookOption);
        command.Add(forceOption);
        command.SetAction(async (parseResult, cancellationToken) =>
            await LockedAsync(services, "index", () => RunAsync(services, parseResult.GetValue(bookOption), parseResult.GetValue(forceOption), cancellationToken), cancellationToken));
        return command;
    }

    public static Command CreateReindex(IServiceProvider services)
    {
        var reasonOption = new Option<string>("--reason") { Description = "Why the index is rebuilt: chunker (boundaries changed) or model (embedding model changed)", Required = true };
        reasonOption.AcceptOnlyFromAmong("chunker", "model");
        var command = new Command("reindex", "Drop every chunk and rebuild the whole index.");
        command.Add(reasonOption);
        command.SetAction(async (parseResult, cancellationToken) => await LockedAsync(services, "reindex", async () =>
        {
            var reason = parseResult.GetValue(reasonOption);
            Console.WriteLine($"Rebuilding the index (reason: {reason})");
            var exit = await RunAsync(services, null, force: true, cancellationToken);
            if (exit == 2)
            {
                return exit;
            }

            if (reason == "model")
            {
                var reembedded = await services.GetRequiredService<BookSummaryEmbedder>().ReembedAsync(cancellationToken);
                Console.WriteLine($"{reembedded} book summaries re-embedded");
            }

            return exit;
        }, cancellationToken));
        return command;
    }

    private static async Task<int> LockedAsync(IServiceProvider services, string command, Func<Task<int>> action, CancellationToken cancellationToken) =>
        DatabaseGate.TryMigrate(services) ? await PipelineGate.RunAsync(services, command, action, cancellationToken) : 2;

    private static async Task<int> RunAsync(IServiceProvider services, string? book, bool force, CancellationToken cancellationToken)
    {
        IReadOnlyList<IndexReport> reports;
        try
        {
            reports = await services.GetRequiredService<BookIndexer>().IndexAsync(book, force, cancellationToken);
        }
        catch (ServiceUnavailableException ex)
        {
            Console.Error.WriteLine("index stopped: " + ex.Message);
            return 2;
        }

        if (reports.Count == 0)
        {
            Console.WriteLine(book is null ? "No converted books to index" : $"No converted book with slug '{book}'");
            return book is null ? 0 : 2;
        }

        Print(reports);
        return reports.Any(r => r.Error is not null) ? 1 : 0;
    }

    public static void Print(IReadOnlyList<IndexReport> reports)
    {
        Console.WriteLine($"{"slug",-40} {"chapters",8} {"chunks",7} {"embedded",8} {"reused",6} {"unchanged",9} {"removed",7}  seconds");
        foreach (var r in reports)
        {
            if (r.Error is not null)
            {
                Console.WriteLine(string.Format(CultureInfo.InvariantCulture, "{0,-40} FAILED: {1}", r.Slug, r.Error));
                continue;
            }

            Console.WriteLine(string.Format(CultureInfo.InvariantCulture, "{0,-40} {1,8} {2,7} {3,8} {4,6} {5,9} {6,7}  {7,6:F1}", r.Slug, r.Chapters, r.Chunks, r.Embedded, r.Reused, r.Unchanged, r.Removed, r.Elapsed.TotalSeconds));
        }
    }
}
