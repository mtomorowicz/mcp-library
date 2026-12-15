using System.CommandLine;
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
        var forceOption = new Option<bool>("--force") { Description = "Convert again even when the source hash already has a manifest" };
        var command = new Command("convert", "Convert raw EPUB and PDF files into chapter Markdown under <DataRoot>/md. Already converted files are skipped by content hash.");
        command.Add(pathArgument);
        command.Add(forceOption);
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

            var reports = await services.GetRequiredService<LibraryConverter>().ConvertAsync(path, markdownRoot, parseResult.GetValue(forceOption), cancellationToken);
            foreach (var report in reports)
            {
                var detail = report.Outcome switch
                {
                    ConversionOutcome.Converted => $"{report.Slug} ({report.Chapters} chapters)",
                    ConversionOutcome.Unchanged => $"{report.Slug} (unchanged)",
                    ConversionOutcome.Unsupported => report.Error ?? "unsupported",
                    _ => report.Error ?? "failed",
                };
                Console.WriteLine($"{report.Outcome,-12} {Path.GetFileName(report.Source),-50} {detail}");
            }

            return reports.Any(r => r.Outcome == ConversionOutcome.Failed) ? 1 : 0;
        });
        return command;
    }
}
