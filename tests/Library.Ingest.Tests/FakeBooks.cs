using System.IO.Compression;
using System.Security.Cryptography;
using Library.Core.Abstractions;
using Library.Core.Model;
using Library.Infrastructure.Conversion;

namespace Library.Ingest.Tests;

/// <summary>Tiny EPUBs whose whole content is a title, and the fakes that take them through the pipeline without pandoc or models.</summary>
internal static class FakeBooks
{
    /// <summary>A book with this title fails to convert.</summary>
    public const string Broken = "BROKEN";

    /// <summary>What the conversion of a book with "Guessed" in its title reports.</summary>
    public const string Warning = "The book has no table of contents; its chapters are cut at the first heading of each file.";

    /// <param name="title">Empty for a book that needs metadata.</param>
    public static void Write(string directory, string file, string title)
    {
        Directory.CreateDirectory(directory);
        using var zip = ZipFile.Open(Path.Combine(directory, file), ZipArchiveMode.Create);
        WriteEntry(zip, "mimetype", "application/epub+zip");
        WriteEntry(zip, "title", title);
    }

    private static void WriteEntry(ZipArchive zip, string name, string content)
    {
        using var writer = new StreamWriter(zip.CreateEntry(name).Open());
        writer.Write(content);
    }

    internal sealed class OneChapterConverter : IConverter
    {
        /// <summary>When set, a conversion reports its start here and then waits for the gate or its cancellation.</summary>
        public (TaskCompletionSource Started, TaskCompletionSource Gate)? Pause { get; set; }

        public BookFormat Format => BookFormat.Epub;

        public ValueTask<BookProbe> ProbeAsync(string sourcePath, CancellationToken cancellationToken)
        {
            using var zip = ZipFile.OpenRead(sourcePath);
            using var reader = new StreamReader(zip.GetEntry("title")!.Open());
            var title = reader.ReadToEnd();
            return ValueTask.FromResult(new BookProbe(title.Length == 0 ? null : title, title.Length == 0 ? [] : [title + " Author"], []));
        }

        public async Task<ConversionResult> ConvertAsync(string sourcePath, string markdownRoot, BookOverrides? manual, CancellationToken cancellationToken)
        {
            if (Pause is { } pause)
            {
                pause.Started.TrySetResult();
                await pause.Gate.Task.WaitAsync(cancellationToken);
            }

            var probe = await ProbeAsync(sourcePath, cancellationToken);
            var title = manual!.Title ?? probe.Title!;
            if (title == Broken)
            {
                throw new InvalidDataException("not a readable book");
            }

            var directory = Directory.CreateDirectory(Path.Combine(markdownRoot, manual.Slug!)).FullName;
            await File.WriteAllTextAsync(Path.Combine(directory, "01.md"), $"# Chapter One\n\nEverything the reader needs to know about {title}.\n", cancellationToken);
            var sha = Convert.ToHexStringLower(SHA256.HashData(await File.ReadAllBytesAsync(sourcePath, cancellationToken)));
            var manifest = new BookManifest(
                new BookMetadata(manual.Slug!, title, manual.Authors ?? probe.Authors, 2000, "en", null, Path.GetFileName(sourcePath), sha),
                BookFormat.Epub, "fake", DateTimeOffset.UtcNow, [new ConvertedChapter(1, "Chapter One", "01.md", 12, false, null)],
                title.Contains("Guessed", StringComparison.Ordinal) ? [Warning] : []);
            BookManifestFile.Write(directory, manifest);
            return new ConversionResult(manifest, directory);
        }
    }

    internal sealed class FailingEmbeddingClient : IEmbeddingClient
    {
        private readonly IngestCliFixture.SeededEmbeddingClient inner = new();

        public int FailFromCall { get; set; } = int.MaxValue;

        public int Calls { get; private set; }

        public Task<IReadOnlyList<ReadOnlyMemory<float>>> EmbedAsync(IReadOnlyList<string> texts, CancellationToken cancellationToken) =>
            ++Calls >= FailFromCall ? throw new HttpRequestException("Connection refused") : inner.EmbedAsync(texts, cancellationToken);
    }

    internal sealed class SwitchableChatClient : IChatCompletionClient
    {
        public bool Down { get; set; }

        public Task<string> CompleteAsync(string systemPrompt, string userPrompt, CancellationToken cancellationToken) =>
            Down ? throw new HttpRequestException("Connection refused")
            : Task.FromResult(systemPrompt.StartsWith("You catalogue", StringComparison.Ordinal) ? """{"summary": "An entry.", "tags": ["classic-ai"]}""" : "A summary.");
    }
}
