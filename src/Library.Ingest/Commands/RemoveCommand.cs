using System.CommandLine;
using Library.Infrastructure.Pipeline;
using Microsoft.Extensions.DependencyInjection;

namespace Library.Ingest.Commands;

internal static class RemoveCommand
{
    public static Command Create(IServiceProvider services)
    {
        var slugArgument = new Argument<string>("slug") { Description = "Book slug, as shown by status" };
        var filesOption = new Option<bool>("--files") { Description = "Also delete the book's Markdown folder under md/" };
        var command = new Command("remove", "Drop a book, its chapters and chunks from the index. The source file in raw/ is never touched; delete it too or the next convert brings the book back.");
        command.Add(slugArgument);
        command.Add(filesOption);
        command.SetAction(async (parseResult, cancellationToken) =>
            DatabaseGate.TryMigrate(services)
                ? await PipelineGate.RunAsync(services, "remove", () => RunAsync(services, parseResult.GetValue(slugArgument)!, parseResult.GetValue(filesOption), cancellationToken), cancellationToken)
                : 2);
        return command;
    }

    private static async Task<int> RunAsync(IServiceProvider services, string slug, bool files, CancellationToken cancellationToken)
    {
        var removal = await services.GetRequiredService<BookRemover>().RemoveAsync(slug, markdown: files, sources: false, cancellationToken);
        Console.WriteLine(removal.FromIndex ? $"{slug}: removed from the index" : $"{slug}: not in the index");
        if (removal.MarkdownDeleted)
        {
            Console.WriteLine($"{slug}: Markdown folder deleted");
        }

        if (removal.Anything)
        {
            return 0;
        }

        Console.WriteLine("Nothing to remove");
        return 2;
    }
}
