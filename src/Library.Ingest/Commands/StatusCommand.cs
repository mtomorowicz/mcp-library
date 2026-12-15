using System.CommandLine;
using System.Globalization;
using Library.Infrastructure.Configuration;
using Library.Infrastructure.Conversion;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace Library.Ingest.Commands;

internal static class StatusCommand
{
    public static Command Create(IServiceProvider services)
    {
        var command = new Command("status", "List converted books with chapter and token counts. Index state is added in phase 3.");
        command.SetAction(parseResult =>
        {
            var options = services.GetRequiredService<IOptions<LibraryOptions>>().Value;
            var markdownRoot = Path.Combine(options.DataRoot, "md");
            var books = BookManifestFile.Enumerate(markdownRoot).ToList();
            if (books.Count == 0)
            {
                Console.WriteLine($"No converted books under {markdownRoot}");
                return 0;
            }

            Console.WriteLine($"{"slug",-40} {"format",-6} {"chapters",8} {"indexable",9} {"tokens",9}  converted");
            foreach (var (_, manifest) in books)
            {
                var indexable = manifest.Chapters.Where(c => !c.SkipIndex).ToList();
                Console.WriteLine(string.Format(
                    CultureInfo.InvariantCulture,
                    "{0,-40} {1,-6} {2,8} {3,9} {4,9:N0}  {5:yyyy-MM-dd HH:mm}",
                    manifest.Book.Slug,
                    manifest.Format.ToString().ToLowerInvariant(),
                    manifest.Chapters.Count,
                    indexable.Count,
                    indexable.Sum(c => c.Tokens),
                    manifest.ConvertedAt.ToLocalTime()));
            }

            return 0;
        });
        return command;
    }
}
