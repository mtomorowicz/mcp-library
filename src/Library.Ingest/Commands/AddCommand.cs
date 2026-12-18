using System.CommandLine;
using Library.Infrastructure;
using Library.Infrastructure.Configuration;
using Library.Infrastructure.Conversion;
using Library.Infrastructure.Indexing;
using Library.Infrastructure.Pipeline;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace Library.Ingest.Commands;

/// <summary>
/// convert, index, generate-index and status in one run. A book that fails is listed at the end and the others go on;
/// a service that stops answering ends the run, because every further book would fail with it.
/// </summary>
internal static class AddCommand
{
    public static Command Create(IServiceProvider services)
    {
        var pathsArgument = new Argument<string[]>("paths")
        {
            Description = "Book files or folders to copy into <DataRoot>/raw first, as seen from inside the container; without any, what is already in raw/ is processed",
            Arity = ArgumentArity.ZeroOrMore,
        };
        var dryRunOption = new Option<bool>("--dry-run") { Description = "Report what convert would do with raw/ and the given paths; copy, convert and index nothing" };
        var command = new Command("add", "Put books on the shelf: copy them into raw/, then convert, index, generate-index (when a summary model is configured) and status. Only new or changed books cost anything. Exit 1 when a book failed, 2 when the run could not start or a service stopped answering.");
        command.Add(pathsArgument);
        command.Add(dryRunOption);
        command.SetAction(async (parseResult, cancellationToken) =>
        {
            var paths = parseResult.GetValue(pathsArgument) ?? [];
            var invalid = paths.Where(p => !Directory.Exists(p) && !(File.Exists(p) && IsBook(p))).ToList();
            if (invalid.Count > 0)
            {
                foreach (var path in invalid)
                {
                    Console.Error.WriteLine(File.Exists(path) ? $"add: {path} is not an EPUB or PDF file" : $"add: {path} does not exist");
                }

                return 2;
            }

            return parseResult.GetValue(dryRunOption)
                ? await PlanAsync(services, paths, cancellationToken)
                : await RunAsync(services, paths, cancellationToken);
        });
        return command;
    }

    private static async Task<int> PlanAsync(IServiceProvider services, IReadOnlyList<string> paths, CancellationToken cancellationToken)
    {
        var dataRoot = services.GetRequiredService<IOptions<LibraryOptions>>().Value.DataRoot;
        var raw = Path.Combine(dataRoot, "raw");
        var failed = false;
        foreach (var source in (Directory.Exists(raw) ? [raw] : Array.Empty<string>()).Concat(paths))
        {
            var reports = await services.GetRequiredService<LibraryConverter>().ConvertAsync(source, Path.Combine(dataRoot, "md"), force: false, dryRun: true, cancellationToken);
            ConvertCommand.Print(reports);
            failed |= reports.Any(r => r.Outcome == ConversionOutcome.Failed);
        }

        return failed ? 1 : 0;
    }

    private static async Task<int> RunAsync(IServiceProvider services, IReadOnlyList<string> paths, CancellationToken cancellationToken)
    {
        if (!DatabaseGate.TryMigrate(services))
        {
            return 2;
        }

        return await PipelineGate.RunAsync(services, "add", () => RunLockedAsync(services, paths, cancellationToken), cancellationToken);
    }

    private static async Task<int> RunLockedAsync(IServiceProvider services, IReadOnlyList<string> paths, CancellationToken cancellationToken)
    {
        var stage = "copy";
        try
        {
            var pipeline = services.GetRequiredService<IngestPipeline>();
            await pipeline.ProbeAsync(cancellationToken);

            var raw = Path.Combine(services.GetRequiredService<IOptions<LibraryOptions>>().Value.DataRoot, "raw");
            Directory.CreateDirectory(raw);
            Copy(paths, raw);

            var run = new ConsoleObserver(services.GetRequiredService<IndexGenerator>().IndexPath);
            await pipeline.RunAsync(new IngestRequest(), run, cancellationToken);

            stage = "status";
            Console.WriteLine();
            await StatusCommand.PrintAsync(services, cancellationToken);

            PrintList("Skipped until their metadata is given by hand:", run.Skipped);
            PrintList("Failed:", run.Failures);
            return run.Failures.Count > 0 ? 1 : 0;
        }
        catch (Exception ex) when (ex is IngestStoppedException || ServiceOutage.Describe(ex, cancellationToken) is not null)
        {
            var (stoppedAt, reason) = ex is IngestStoppedException stopped ? (stopped.Stage, stopped.Message) : (stage, ServiceOutage.Describe(ex, cancellationToken)!);
            Console.Error.WriteLine($"add stopped at {stoppedAt}: {reason}");
            Console.Error.WriteLine("Run it again once the service is back; finished work is not repeated.");
            return 2;
        }
    }

    /// <summary>Prints each stage's table as it ends and keeps what the closing lists need.</summary>
    private sealed class ConsoleObserver(string indexPath) : IIngestObserver
    {
        public List<string> Skipped { get; } = [];

        public List<string> Failures { get; } = [];

        public void Converted(IReadOnlyList<ConversionReport> reports)
        {
            ConvertCommand.Print(reports);
            Skipped.AddRange(reports.Where(r => r.Outcome == ConversionOutcome.NeedsMetadata).Select(r => $"{Path.GetFileName(r.Source)}: {r.Note}"));
            Failures.AddRange(reports.Where(r => r.Outcome == ConversionOutcome.Failed).Select(r => $"{Path.GetFileName(r.Source)}: not converted: {r.Error}"));
        }

        public void Indexed(IReadOnlyList<IndexReport> reports)
        {
            if (reports.Count > 0)
            {
                Console.WriteLine();
                IndexCommand.Print(reports);
            }

            Failures.AddRange(reports.Where(r => r.Error is not null).Select(r => $"{r.Slug}: not indexed: {r.Error}"));
        }

        public void Summarised(IReadOnlyList<IndexGenerationReport>? reports)
        {
            Console.WriteLine();
            if (reports is null)
            {
                Console.WriteLine("No summary model is configured (LITELLM_URL); summaries and tags were skipped");
                return;
            }

            if (reports.Count > 0)
            {
                GenerateIndexCommand.Print(reports, indexPath);
            }

            Failures.AddRange(reports.Where(GenerateIndexCommand.HasFailures).Select(r => $"{r.Slug}: summaries incomplete; run generate-index to retry"));
        }
    }

    private static void Copy(IReadOnlyList<string> paths, string raw)
    {
        foreach (var source in paths.SelectMany(p => Directory.Exists(p) ? Directory.GetFiles(p).Where(IsBook).Order(StringComparer.OrdinalIgnoreCase).ToArray() : [p]))
        {
            var name = Path.GetFileName(source);
            var target = Path.Combine(raw, name);
            if (File.Exists(target))
            {
                Console.WriteLine($"{"Present",-12} {name,-50} already in raw/, not copied");
                continue;
            }

            // Renamed into place so an interrupted copy never looks like a book.
            var partial = target + ".part";
            File.Copy(source, partial, overwrite: true);
            File.Move(partial, target);
            Console.WriteLine($"{"Copied",-12} {name}");
        }
    }

    private static void PrintList(string heading, List<string> lines)
    {
        if (lines.Count == 0)
        {
            return;
        }

        Console.WriteLine();
        Console.WriteLine(heading);
        foreach (var line in lines)
        {
            Console.WriteLine("  " + line);
        }
    }

    private static bool IsBook(string path) =>
        Path.GetExtension(path) is var extension && (extension.Equals(".epub", StringComparison.OrdinalIgnoreCase) || extension.Equals(".pdf", StringComparison.OrdinalIgnoreCase));
}
