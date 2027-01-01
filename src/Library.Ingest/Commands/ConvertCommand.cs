using System.CommandLine;
using Library.Core.Abstractions;
using Library.Infrastructure.Configuration;
using Library.Infrastructure.Conversion;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace Library.Ingest.Commands;

internal static class ConvertCommand
{
    public static Command Create(IServiceProvider services)
    {
        var pathArgument = new Argument<string>("path")
        {
            Description = "A book file or a directory of books; defaults to <DataRoot>/raw",
            Arity = ArgumentArity.ZeroOrOne,
        };
        var forceOption = new Option<bool>("--force") { Description = "Convert again even when the source hash already has a manifest, and convert duplicates under a numbered slug instead of skipping them" };
        var dryRunOption = new Option<bool>("--dry-run") { Description = "Hash and probe every file and print what would happen (Planned, Unchanged, Duplicate, NeedsMetadata) without converting anything" };
        var titleOption = new Option<string?>("--title") { Description = "Title to use instead of the file's own; a single file only" };
        var authorOption = new Option<string[]>("--author") { Description = "Author to use instead of the file's own; repeat for several; a single file only", AllowMultipleArgumentsPerToken = false };
        var slugOption = new Option<string?>("--slug") { Description = "Directory name under md/ to write; a single file only" };
        var command = new Command("convert", "Convert raw EPUB and PDF files into chapter Markdown under <DataRoot>/md. Already converted files are skipped by content hash; another copy of a book on the shelf (same ISBN, or near-identical title and author) is reported as a duplicate, except that an EPUB replaces a PDF of the same book under its slug.");
        command.Add(pathArgument);
        command.Add(forceOption);
        command.Add(dryRunOption);
        command.Add(titleOption);
        command.Add(authorOption);
        command.Add(slugOption);
        command.SetAction(async (parseResult, cancellationToken) =>
        {
            var options = services.GetRequiredService<IOptions<LibraryOptions>>().Value;
            var path = parseResult.GetValue(pathArgument) ?? Path.Combine(options.DataRoot, "raw");
            var markdownRoot = Path.Combine(options.DataRoot, "md");
            if (!File.Exists(path) && !Directory.Exists(path))
            {
                Console.Error.WriteLine($"convert: {path} does not exist");
                return 2;
            }

            var authors = parseResult.GetValue(authorOption) ?? [];
            var overrides = parseResult.GetValue(titleOption) is null && authors.Length == 0 && parseResult.GetValue(slugOption) is null
                ? null
                : new BookOverrides(parseResult.GetValue(slugOption), parseResult.GetValue(titleOption), authors.Length == 0 ? null : authors);
            if (overrides is not null && Directory.Exists(path))
            {
                Console.Error.WriteLine("convert: --title, --author and --slug apply to a single file, not to a directory");
                return 2;
            }

            var reports = await services.GetRequiredService<LibraryConverter>().ConvertAsync(path, markdownRoot, parseResult.GetValue(forceOption), parseResult.GetValue(dryRunOption), overrides, cancellationToken);
            Print(reports);
            return reports.Any(r => r.Outcome == ConversionOutcome.Failed) ? 1 : 0;
        });
        return command;
    }

    public static void Print(IReadOnlyList<ConversionReport> reports)
    {
        foreach (var report in reports)
        {
            var detail = report.Outcome switch
            {
                ConversionOutcome.Converted => $"{report.Slug} ({report.Chapters} chapters{(report.Note is null ? "" : "; " + report.Note)})",
                ConversionOutcome.Unchanged => $"{report.Slug} (unchanged)",
                ConversionOutcome.Duplicate => report.Note ?? "duplicate",
                ConversionOutcome.Planned => report.Note ?? "would convert",
                ConversionOutcome.NeedsMetadata => report.Note ?? "needs metadata",
                ConversionOutcome.Unsupported => report.Error ?? "unsupported",
                _ => report.Error ?? "failed",
            };
            Console.WriteLine($"{report.Outcome,-12} {Path.GetFileName(report.Source),-50} {detail}");
            foreach (var warning in report.Warnings ?? [])
            {
                Console.WriteLine($"{"",-12} ! {warning}");
            }
        }
    }
}
