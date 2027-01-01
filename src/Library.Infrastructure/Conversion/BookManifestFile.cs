using System.Text.Json;
using System.Text.Json.Serialization;
using Library.Core.Model;

namespace Library.Infrastructure.Conversion;

public static class BookManifestFile
{
    public const string FileName = "book.json";

    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.SnakeCaseLower) },
    };

    public static void Write(string bookDirectory, BookManifest manifest)
    {
        var path = Path.Combine(bookDirectory, FileName);
        var temp = path + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(manifest, Options));
        File.Move(temp, path, overwrite: true);
    }

    public static BookManifest Read(string path) =>
        TryRead(path) ?? throw new InvalidDataException($"{path} is not a valid book manifest");

    public static BookManifest? TryRead(string path)
    {
        if (!File.Exists(path))
        {
            return null;
        }

        try
        {
            // "{}" is JSON and no manifest, and neither is a book without the fields every reader of it relies on.
            return JsonSerializer.Deserialize<BookManifest>(File.ReadAllText(path), Options) is { Book: { Slug: not null, Title: not null, SourceSha256: not null, Authors: not null }, Chapters: not null } manifest
                ? manifest
                : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>Every manifest under the Markdown root, keyed by book directory.</summary>
    public static IEnumerable<(string Directory, BookManifest Manifest)> Enumerate(string markdownRoot)
    {
        if (!Directory.Exists(markdownRoot))
        {
            yield break;
        }

        foreach (var directory in Directory.EnumerateDirectories(markdownRoot).Order(StringComparer.Ordinal))
        {
            var manifest = TryRead(Path.Combine(directory, FileName));
            if (manifest is not null)
            {
                yield return (directory, manifest);
            }
        }
    }
}
