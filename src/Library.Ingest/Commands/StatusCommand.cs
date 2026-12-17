using Library.Infrastructure.Indexing;
using System.CommandLine;
using System.Globalization;
using Library.Core.Abstractions;
using Library.Infrastructure.Configuration;
using Library.Infrastructure.Conversion;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace Library.Ingest.Commands;

internal static class StatusCommand
{
    public static Command Create(IServiceProvider services)
    {
        var command = new Command("status", "Converted books with chapter and token counts, and what the index holds for each.");
        command.SetAction(async (_, cancellationToken) =>
        {
            if (!DatabaseGate.TryRead(services))
            {
                return 2;
            }

            await PrintAsync(services, cancellationToken);
            return 0;
        });
        return command;
    }

    public static async Task PrintAsync(IServiceProvider services, CancellationToken cancellationToken)
    {
        var options = services.GetRequiredService<IOptions<LibraryOptions>>().Value;
        var markdownRoot = Path.Combine(options.DataRoot, "md");
        var books = BookManifestFile.Enumerate(markdownRoot).ToList();
        var index = (await services.GetRequiredService<ILibraryStore>().GetIndexStatusAsync(cancellationToken))
            .ToDictionary(s => s.Slug, StringComparer.OrdinalIgnoreCase);
        if (books.Count == 0 && index.Count == 0)
        {
            Console.WriteLine($"No converted books under {markdownRoot} and nothing indexed");
            return;
        }

        Console.WriteLine($"{"slug",-40} {"fmt",-4} {"lang",-4} {"chapters",8} {"tokens",9} {"chunks",7} {"missing",7} {"chunker",7}  {"model",-14} indexed");
        foreach (var slug in books.Select(b => b.Manifest.Book.Slug).Union(index.Keys, StringComparer.OrdinalIgnoreCase).Order(StringComparer.Ordinal))
        {
            var manifest = books.FirstOrDefault(b => string.Equals(b.Manifest.Book.Slug, slug, StringComparison.OrdinalIgnoreCase)).Manifest;
            index.TryGetValue(slug, out var status);
            var indexable = manifest?.Chapters.Where(c => !c.SkipIndex).ToList();
            Console.WriteLine(string.Format(
                CultureInfo.InvariantCulture,
                "{0,-40} {1,-4} {9,-4} {2,8} {3,9} {4,7} {5,7} {6,7}  {7,-14} {8}",
                slug,
                manifest is null ? "-" : manifest.Format.ToString().ToLowerInvariant(),
                manifest is null ? "-" : FormattableString.Invariant($"{indexable!.Count}/{manifest.Chapters.Count}"),
                indexable is null ? "-" : indexable.Sum(c => c.Tokens).ToString("N0", CultureInfo.InvariantCulture),
                status?.Chunks.ToString(CultureInfo.InvariantCulture) ?? "-",
                status is null ? "-" : status.ChaptersWithoutChunks.ToString(CultureInfo.InvariantCulture),
                status?.ChunkerVersion?.ToString(CultureInfo.InvariantCulture) ?? "-",
                Shorten(status?.EmbedModel),
                status?.IndexedAt?.ToLocalTime().ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture) ?? "not indexed",
                manifest?.Book.Language ?? "-"));
        }

        // Decision of Dec 16, 2026: the shelf file stays complete; its size is watched here and revisited past 8k tokens.
        var indexPath = Path.Combine(options.DataRoot, IndexGenerator.RelativePath);
        if (File.Exists(indexPath))
        {
            var text = await File.ReadAllTextAsync(indexPath, cancellationToken);
            var tokens = services.GetRequiredService<ITokenCounter>().Count(text);
            Console.WriteLine();
            Console.WriteLine(string.Format(CultureInfo.InvariantCulture, "{0}: {1:N0} tokens, {2} lines (served as library://index; revisit past 8,000 tokens)", IndexGenerator.RelativePath, tokens, text.Count(c => c == '\n')));
        }
    }

    private static string Shorten(string? model)
    {
        if (model is null)
        {
            return "-";
        }

        var slash = model.LastIndexOf('/');
        var name = slash >= 0 ? model[(slash + 1)..] : model;
        return name.Length > 14 ? name[..14] : name;
    }
}
