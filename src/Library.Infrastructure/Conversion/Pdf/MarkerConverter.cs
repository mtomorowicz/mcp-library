using Library.Core.Abstractions;
using Library.Core.Model;
using Library.Core.Text;
using Library.Infrastructure.Conversion.Epub;
using Library.Infrastructure.Markdown;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Library.Infrastructure.Conversion.Pdf;

/// <summary>PDF to chapter Markdown through marker, then the same chapter files and manifest as the EPUB path.</summary>
internal sealed partial class MarkerConverter(
    ProcessRunner runner,
    PdfText pdfText,
    ITokenCounter tokens,
    IOptions<ConversionOptions> options,
    ILogger<MarkerConverter> logger) : IConverter
{
    public BookFormat Format => BookFormat.Pdf;

    /// <summary>
    /// Info dictionary first; then the first pages through pdftotext for the ISBNs and the copyright year. A file with an
    /// ISBN but no Info title is known by the ISBN and labelled after its file name; with neither, the title is null and
    /// the caller reports the file as needing metadata (guessing it from the first page was tried and dropped: a wrong
    /// title makes a stray slug).
    /// </summary>
    public async ValueTask<BookProbe> ProbeAsync(string sourcePath, CancellationToken cancellationToken)
    {
        var (infoTitle, infoAuthor) = PdfInfo.Read(sourcePath);
        var text = await pdfText.ReadAsync(options.Value.PdftotextPath, sourcePath, cancellationToken).ConfigureAwait(false);
        var isbns = PdfText.Isbns(text);
        var title = infoTitle ?? (isbns.Count > 0 ? Humanise(Path.GetFileNameWithoutExtension(sourcePath)) : null);
        return new BookProbe(title, AuthorNames.Split(infoAuthor), isbns, PdfText.CopyrightYear(text));
    }

    public async Task<ConversionResult> ConvertAsync(string sourcePath, string markdownRoot, BookOverrides? manual, CancellationToken cancellationToken)
    {
        var marker = ToolLocator.Find(options.Value.MarkerPath)
            ?? throw new ToolException($"marker_single not found (looked for '{options.Value.MarkerPath}'); run inside the ingest container or set Conversion:MarkerPath");

        var sha256 = await EpubConverter.HashAsync(sourcePath, cancellationToken).ConfigureAwait(false);
        var probe = await ProbeAsync(sourcePath, cancellationToken).ConfigureAwait(false);
        var title = manual?.Title ?? probe.Title ?? Humanise(Path.GetFileNameWithoutExtension(sourcePath));
        var slug = manual?.Slug ?? Slugger.Unique(markdownRoot, title, sha256);
        var bookDirectory = Path.Combine(markdownRoot, slug);
        string? output = null;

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

            output = BookOutput.Stage(markdownRoot, slug);
            var assets = Path.Combine(output, "assets");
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
            File.Copy(markdownFile, Path.Combine(output, "_marker.md"), overwrite: true);
            if (File.Exists(metaPath))
            {
                File.Copy(metaPath, Path.Combine(output, "_marker_meta.json"), overwrite: true);
            }

            markdown = MarkerOutput.RewriteImageLinks(markdown, "assets");
            var chapters = new List<ConvertedChapter>();
            foreach (var chapter in PdfChapterSplitter.Split(MarkerOutput.Clean(MarkerOutput.ReadLines(markdown))))
            {
                var body = MarkdownNormaliser.EnsureTitleHeading(MarkdownNormaliser.Normalise(chapter.Markdown), chapter.Title);
                var chapterFile = ChapterFiles.NameFor(chapter.Ordinal, chapter.Title);
                var converted = new ConvertedChapter(chapter.Ordinal, chapter.Title, chapterFile, tokens.Count(body), chapter.SkipIndex, chapter.SourcePages.Length > 0 ? chapter.SourcePages : null);
                await File.WriteAllTextAsync(Path.Combine(output, chapterFile), ChapterFrontMatter.For(slug, converted).Render(body), cancellationToken).ConfigureAwait(false);
                chapters.Add(converted);
                Log.ChapterWritten(logger, slug, converted.Ordinal, converted.Title, converted.Tokens, converted.SourcePages ?? "?");
            }

            // A PDF carries no language field; the text decides, and the manifest can be corrected by hand.
            var guess = LanguageGuess.Guess(markdown);
            var language = guess ?? "en";
            Log.LanguageGuessed(logger, slug, language);
            var warnings = new List<string>();
            if (guess is null)
            {
                warnings.Add(ConversionWarnings.LanguageUndecided(language));
            }

            if (chapters.Count(c => !c.SkipIndex) > 1 && ChapterNumbers.Of(chapters.Select(c => c.Title).ToList()).All(n => n is null))
            {
                warnings.Add(ConversionWarnings.NoChapterNumbers);
            }

            warnings.AddRange(ConversionWarnings.ForChapters(chapters));
            var metadata = new BookMetadata(
                slug,
                title,
                manual?.Authors ?? probe.Authors,
                probe.Year,
                language,
                Isbn: probe.Isbns.Count > 0 ? probe.Isbns[0] : null,
                Path.GetFileName(sourcePath),
                sha256);
            var manifest = new BookManifest(metadata, BookFormat.Pdf, $"marker {options.Value.MarkerVersion}", DateTimeOffset.UtcNow, chapters, warnings);
            BookManifestFile.Write(output, manifest);
            BookOutput.Commit(output, bookDirectory);
            return new ConversionResult(manifest, bookDirectory);
        }
        finally
        {
            if (output is not null)
            {
                BookOutput.Discard(output);
            }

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


    internal static string Humanise(string stem)
    {
        var words = stem.Replace('_', ' ').Replace('-', ' ').Split(' ', StringSplitOptions.RemoveEmptyEntries);
        return string.Join(' ', words);
    }

    private static partial class Log
    {
        [LoggerMessage(Level = LogLevel.Information, Message = "{Slug}: language {Language} taken from the text (en when undecided)")]
        public static partial void LanguageGuessed(ILogger logger, string slug, string language);

        [LoggerMessage(Level = LogLevel.Information, Message = "marker: converting {File} (minutes, GPU recommended)")]
        public static partial void MarkerStarting(ILogger logger, string file);

        [LoggerMessage(Level = LogLevel.Information, Message = "{Slug}: chapter {Ordinal} \"{Title}\" written ({Tokens} tokens, pages {Pages})")]
        public static partial void ChapterWritten(ILogger logger, string slug, int ordinal, string title, int tokens, string pages);
    }
}
