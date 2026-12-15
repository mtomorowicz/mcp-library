using Library.Core.Abstractions;
using Library.Core.Model;
using Library.Infrastructure.Conversion.Epub;
using Library.Infrastructure.Markdown;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Library.Infrastructure.Conversion.Pdf;

/// <summary>PDF to chapter Markdown through marker, then the same chapter files and manifest as the EPUB path.</summary>
internal sealed partial class MarkerConverter(
    ProcessRunner runner,
    ITokenCounter tokens,
    IOptions<ConversionOptions> options,
    ILogger<MarkerConverter> logger) : IConverter
{
    public BookFormat Format => BookFormat.Pdf;

    public async Task<ConversionResult> ConvertAsync(string sourcePath, string markdownRoot, CancellationToken cancellationToken)
    {
        var marker = ToolLocator.Find(options.Value.MarkerPath)
            ?? throw new ToolException($"marker_single not found (looked for '{options.Value.MarkerPath}'); run inside the ingest container or set Conversion:MarkerPath");

        var sha256 = await EpubConverter.HashAsync(sourcePath, cancellationToken).ConfigureAwait(false);
        var (infoTitle, infoAuthor) = PdfInfo.Read(sourcePath);
        var title = infoTitle ?? Humanise(Path.GetFileNameWithoutExtension(sourcePath));
        var slug = Slugger.Unique(markdownRoot, title, sha256);
        var bookDirectory = Path.Combine(markdownRoot, slug);

        var scratch = Directory.CreateTempSubdirectory("mcp-library-pdf-");
        try
        {
            string[] arguments = [sourcePath, "--output_dir", scratch.FullName, "--output_format", "markdown", "--paginate_output"];
            var fileName = Path.GetFileName(sourcePath);
            Log.MarkerStarting(logger, fileName);
            var result = await runner.RunAsync(marker, arguments, null, TimeSpan.FromMinutes(options.Value.ToolTimeoutMinutes), cancellationToken).ConfigureAwait(false);
            result.EnsureSuccess();

            var markdownFile = Directory.EnumerateFiles(scratch.FullName, "*.md", SearchOption.AllDirectories).FirstOrDefault()
                ?? throw new ToolException("marker produced no Markdown file");
            var outputDirectory = Path.GetDirectoryName(markdownFile)!;
            var markdown = await File.ReadAllTextAsync(markdownFile, cancellationToken).ConfigureAwait(false);
            var metaPath = Path.ChangeExtension(markdownFile, null) + "_meta.json";

            Directory.CreateDirectory(bookDirectory);
            var assets = Path.Combine(bookDirectory, "assets");
            foreach (var image in MarkerOutput.ImageNames(markdown))
            {
                var produced = Path.Combine(outputDirectory, image);
                if (File.Exists(produced))
                {
                    Directory.CreateDirectory(assets);
                    File.Copy(produced, Path.Combine(assets, image), overwrite: true);
                }
            }

            // marker's raw output stays beside the chapters: the splitter's heuristics are judged against it.
            File.Copy(markdownFile, Path.Combine(bookDirectory, "_marker.md"), overwrite: true);
            if (File.Exists(metaPath))
            {
                File.Copy(metaPath, Path.Combine(bookDirectory, "_marker_meta.json"), overwrite: true);
            }

            markdown = MarkerOutput.RewriteImageLinks(markdown, "assets");
            var chapters = new List<ConvertedChapter>();
            foreach (var chapter in PdfChapterSplitter.Split(MarkerOutput.Clean(MarkerOutput.ReadLines(markdown))))
            {
                var body = MarkdownNormaliser.EnsureTitleHeading(MarkdownNormaliser.Normalise(chapter.Markdown), chapter.Title);
                var chapterFile = ChapterFiles.NameFor(chapter.Ordinal, chapter.Title);
                var converted = new ConvertedChapter(chapter.Ordinal, chapter.Title, chapterFile, tokens.Count(body), chapter.SkipIndex, chapter.SourcePages.Length > 0 ? chapter.SourcePages : null);
                await File.WriteAllTextAsync(Path.Combine(bookDirectory, chapterFile), ChapterFrontMatter.For(slug, converted).Render(body), cancellationToken).ConfigureAwait(false);
                chapters.Add(converted);
                Log.ChapterWritten(logger, slug, converted.Ordinal, converted.Title, converted.Tokens, converted.SourcePages ?? "?");
            }

            var metadata = new BookMetadata(
                slug,
                title,
                infoAuthor is null ? [] : [infoAuthor],
                Year: null,
                "en",
                Isbn: null,
                Path.GetFileName(sourcePath),
                sha256);
            var manifest = new BookManifest(metadata, BookFormat.Pdf, $"marker {await MarkerVersionAsync(marker, cancellationToken).ConfigureAwait(false)}", DateTimeOffset.UtcNow, chapters);
            BookManifestFile.Write(bookDirectory, manifest);
            return new ConversionResult(manifest, bookDirectory);
        }
        finally
        {
            try
            {
                scratch.Delete(recursive: true);
            }
            catch (IOException)
            {
                // Temp cleanup is best effort.
            }
        }
    }

    private async Task<string> MarkerVersionAsync(string marker, CancellationToken cancellationToken)
    {
        var python = Path.Combine(Path.GetDirectoryName(marker)!, "python");
        var result = await runner.RunAsync(python, ["-c", "import importlib.metadata as m; print(m.version('marker-pdf'))"], null, TimeSpan.FromSeconds(60), cancellationToken).ConfigureAwait(false);
        return result.ExitCode == 0 ? result.StandardOutput.Trim() : "unknown";
    }

    internal static string Humanise(string stem)
    {
        var words = stem.Replace('_', ' ').Replace('-', ' ').Split(' ', StringSplitOptions.RemoveEmptyEntries);
        return string.Join(' ', words);
    }

    private static partial class Log
    {
        [LoggerMessage(Level = LogLevel.Information, Message = "marker: converting {File} (minutes, GPU recommended)")]
        public static partial void MarkerStarting(ILogger logger, string file);

        [LoggerMessage(Level = LogLevel.Information, Message = "{Slug}: chapter {Ordinal} \"{Title}\" written ({Tokens} tokens, pages {Pages})")]
        public static partial void ChapterWritten(ILogger logger, string slug, int ordinal, string title, int tokens, string pages);
    }
}
