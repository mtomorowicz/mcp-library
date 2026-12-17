using System.CommandLine;
using Library.Core.Abstractions;
using Library.Infrastructure.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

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
        {
            if (!DatabaseGate.TryMigrate(services))
            {
                return 2;
            }

            var slug = parseResult.GetValue(slugArgument)!;
            var removed = await services.GetRequiredService<ILibraryStore>().DeleteBookAsync(slug, cancellationToken);
            Console.WriteLine(removed ? $"{slug}: removed from the index" : $"{slug}: not in the index");

            var deletedFiles = false;
            if (parseResult.GetValue(filesOption))
            {
                var directory = Path.Combine(services.GetRequiredService<IOptions<LibraryOptions>>().Value.DataRoot, "md", slug);
                if (Directory.Exists(directory))
                {
                    Directory.Delete(directory, recursive: true);
                    Console.WriteLine($"{slug}: Markdown folder deleted");
                    deletedFiles = true;
                }
            }

            if (removed || deletedFiles)
            {
                return 0;
            }

            Console.WriteLine("Nothing to remove");
            return 2;
        });
        return command;
    }
}
