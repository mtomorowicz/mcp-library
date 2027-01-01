using System.CommandLine;
using Library.Infrastructure.Configuration;
using Library.Infrastructure.Conversion.Pdf;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace Library.Ingest.Commands;

internal static class ResplitCommand
{
    public static Command Create(IServiceProvider services)
    {
        var bookOption = new Option<string[]>("--book") { Description = "Only this PDF book (slug); repeat for several. Without it every PDF book is cut again", AllowMultipleArgumentsPerToken = false };
        var dryRunOption = new Option<bool>("--dry-run") { Description = "Print which books would change (Planned) and which would not (Unchanged) without writing anything" };
        var command = new Command("resplit", "Cut PDF books into chapters again from the marker output kept beside them, with the chapter rules of this version. Takes seconds and needs neither marker nor a GPU; a book whose chapters come out the same is left alone. Run index afterwards.");
        command.Add(bookOption);
        command.Add(dryRunOption);
        command.SetAction(async (parseResult, cancellationToken) =>
        {
            var markdownRoot = Path.Combine(services.GetRequiredService<IOptions<LibraryOptions>>().Value.DataRoot, "md");
            var books = parseResult.GetValue(bookOption) ?? [];
            var reports = await services.GetRequiredService<PdfResplitter>().ResplitAsync(markdownRoot, books.Length == 0 ? null : books, parseResult.GetValue(dryRunOption), cancellationToken);
            if (reports.Count == 0)
            {
                Console.WriteLine("No PDF books under md/");
                return 0;
            }

            foreach (var report in reports)
            {
                var detail = report.Outcome == ResplitOutcome.Unchanged ? $"{report.ChaptersAfter} chapters, as they are" : report.Detail;
                Console.WriteLine($"{report.Outcome,-14} {report.Slug,-50} {detail}");
                foreach (var warning in report.Warnings ?? [])
                {
                    Console.WriteLine($"{"",-14} ! {warning}");
                }
            }

            if (reports.Any(r => r.Outcome == ResplitOutcome.Recut))
            {
                Console.WriteLine();
                Console.WriteLine("Run index to bring search up to date; with summaries set up, generate-index after it.");
            }

            return reports.Any(r => r.Outcome == ResplitOutcome.Failed) ? 1 : 0;
        });
        return command;
    }
}
