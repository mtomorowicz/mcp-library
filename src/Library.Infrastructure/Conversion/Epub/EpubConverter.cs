using Library.Core.Chunking;
using System.Text.RegularExpressions;
using System.Security.Cryptography;
using Library.Core.Abstractions;
using Library.Core.Model;
using Library.Core.Text;
using Library.Infrastructure.Markdown;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Library.Infrastructure.Conversion.Epub;

/// <summary>EPUB to chapter Markdown: unzip, fix code blocks, pandoc each content document, group by the table of contents.</summary>
internal sealed partial class EpubConverter(
    ProcessRunner runner,
    ITokenCounter tokens,
    IOptions<ConversionOptions> options,
    ILogger<EpubConverter> logger) : IConverter
{
    public BookFormat Format => BookFormat.Epub;

    public ValueTask<BookProbe> ProbeAsync(string sourcePath, CancellationToken cancellationToken)
    {
        var metadata = EpubPackage.Open(sourcePath).Metadata;
        return ValueTask.FromResult(new BookProbe(TitleOf(metadata, sourcePath), metadata.Creators, metadata.Isbn is null ? [] : [metadata.Isbn], metadata.Year));
    }

    private static string TitleOf(EpubMetadata metadata, string sourcePath) =>
        metadata.Title.Length > 0 ? metadata.Title : Path.GetFileNameWithoutExtension(sourcePath);

    public async Task<ConversionResult> ConvertAsync(string sourcePath, string markdownRoot, BookOverrides? manual, CancellationToken cancellationToken)
    {
        var pandoc = ToolLocator.Find(options.Value.PandocPath)
            ?? throw new ToolException($"pandoc not found (looked for '{options.Value.PandocPath}'); install it or set Conversion:PandocPath");

        var package = EpubPackage.Open(sourcePath);
        var sha256 = await HashAsync(sourcePath, cancellationToken).ConfigureAwait(false);
        var title = manual?.Title ?? TitleOf(package.Metadata, sourcePath);
        var slug = manual?.Slug ?? Slugger.Unique(markdownRoot, title, sha256);
        var bookDirectory = Path.Combine(markdownRoot, slug);
        var output = BookOutput.Stage(markdownRoot, slug);

        var scratch = Directory.CreateTempSubdirectory("mcp-library-epub-");
        try
        {
            package.ExtractTo(scratch.FullName, options.Value.MaxUnpackedMb * 1024L * 1024L);
            // pandoc writes the title of a link or a picture into the Markdown as it stands, quotes, brackets and
            // line breaks included, so a title could hold a second picture of its own. The filter drops titles where
            // pandoc itself has read them; the name of its file is one no book can have put there.
            var filter = Path.Combine(scratch.FullName, $"mcp-library-{Guid.NewGuid():N}.lua");
            await File.WriteAllTextAsync(filter, NoTitles, cancellationToken).ConfigureAwait(false);
            var pictures = new BookPictures(output);
            var deadline = new ConversionDeadline(TimeSpan.FromMinutes(options.Value.EpubTimeoutMinutes));
            var documents = package.Spine.Where(d => PathInside(scratch.FullName, d) is { } path && File.Exists(path)).ToList();
            var warnings = new List<string>();
            if (documents.Count is > 0 and var found && found < package.Spine.Count)
            {
                warnings.Add(ConversionWarnings.MissingDocuments(package.Spine.Count - found));
            }

            foreach (var document in documents)
            {
                var path = PathInside(scratch.FullName, document)!;
                var html = HtmlDocument.Decode(await File.ReadAllBytesAsync(path, cancellationToken).ConfigureAwait(false));
                var folder = Path.GetDirectoryName(document) ?? "";
                html = HtmlDocument.OwnSources(html, source => PictureFile(scratch.FullName, folder, source) is { } file ? pictures.Copy(file) : null);
                await File.WriteAllTextAsync(path, HtmlTables.Flatten(HtmlPrePass.Apply(html)), cancellationToken).ConfigureAwait(false);
                deadline.Check();
            }

            var navigation = package.Navigation;
            if (!navigation.Any(e => documents.Contains(e.Href)))
            {
                // No table of contents, or one that points nowhere: the first heading of each document stands in.
                navigation = documents
                    .Select(d => (Document: d, Heading: HtmlDocument.FirstHeading(File.ReadAllText(PathInside(scratch.FullName, d)!))))
                    .Where(d => d.Heading is not null)
                    .Select(d => new NavEntry(d.Heading!, d.Document, null))
                    .ToList();
                Log.NoTableOfContents(logger, slug, navigation.Count);
                warnings.Add(ConversionWarnings.NoTableOfContents);
            }

            var split = AnchorSplitter.Apply(documents, navigation, d => File.ReadAllText(PathInside(scratch.FullName, d)!));
            foreach (var (document, html) in split.Documents)
            {
                await File.WriteAllTextAsync(PathInside(scratch.FullName, document)!, html, cancellationToken).ConfigureAwait(false);
            }

            var plan = ChapterPlanner.Plan(split.Spine, split.Navigation, title);
            var chapters = new List<ConvertedChapter>(plan.Count);
            var tablesLost = new List<(int Ordinal, int Count)>();
            string? sample = null;
            foreach (var planned in plan)
            {
                var markdown = await RenderChapterAsync(pandoc, scratch.FullName, filter, output, pictures, planned, deadline, cancellationToken).ConfigureAwait(false);
                sample ??= planned.SkipIndex ? null : markdown;
                var fileName = ChapterFiles.NameFor(planned.Ordinal, planned.Title);
                var chapter = new ConvertedChapter(planned.Ordinal, planned.Title, fileName, tokens.Count(markdown), planned.SkipIndex, SourcePages: null);
                var content = ChapterFrontMatter.For(slug, chapter).Render(markdown);
                await File.WriteAllTextAsync(Path.Combine(output, fileName), content, cancellationToken).ConfigureAwait(false);
                chapters.Add(chapter);
                Log.ChapterWritten(logger, slug, chapter.Ordinal, chapter.Title, chapter.Tokens);
                if (markdown.Split(HtmlTables.Lost).Length - 1 is > 0 and var lost)
                {
                    Log.TablesLost(logger, slug, chapter.Ordinal, lost);
                    tablesLost.Add((chapter.Ordinal, lost));
                }
            }

            if (chapters.Count == 0)
            {
                throw new InvalidDataException("The EPUB has nothing to read: its reading order names no document that is in the book");
            }

            var language = package.Metadata.Language;
            if (language.Length == 0)
            {
                var guess = LanguageGuess.Guess(sample ?? "");
                language = guess ?? "en";
                Log.LanguageGuessed(logger, slug, language);
                warnings.Add(guess is null ? ConversionWarnings.LanguageUndecided(language) : ConversionWarnings.LanguageFromText(language));
            }

            if (tablesLost.Count > 0)
            {
                warnings.Add(ConversionWarnings.TablesLost(tablesLost));
            }

            warnings.AddRange(ConversionWarnings.ForChapters(chapters));

            var metadata = new BookMetadata(
                slug,
                title,
                manual?.Authors ?? package.Metadata.Creators,
                package.Metadata.Year,
                language,
                package.Metadata.Isbn,
                Path.GetFileName(sourcePath),
                sha256)
            {
                Description = package.Metadata.Description,
            };
            var manifest = new BookManifest(metadata, BookFormat.Epub, $"pandoc {await PandocVersionAsync(pandoc, cancellationToken).ConfigureAwait(false)}", DateTimeOffset.UtcNow, chapters, warnings);
            BookManifestFile.Write(output, manifest);
            BookOutput.Commit(output, bookDirectory);
            return new ConversionResult(manifest, bookDirectory);
        }
        finally
        {
            BookOutput.Discard(output);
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

    private async Task<string> RenderChapterAsync(string pandoc, string scratch, string filter, string bookDirectory, BookPictures pictures, PlannedChapter planned, ConversionDeadline deadline, CancellationToken cancellationToken)
    {
        var parts = new List<string>();
        foreach (var document in planned.Documents)
        {
            var path = Path.Combine(scratch, document);
            if (!File.Exists(path))
            {
                continue;
            }

            var result = await runner.RunAsync(pandoc, PandocArguments(path, filter), bookDirectory, TimeSpan.FromMinutes(options.Value.ToolTimeoutMinutes), cancellationToken).ConfigureAwait(false);
            result.EnsureSuccess();
            parts.Add(pictures.Settle(NoTildeFences(result.StandardOutput)));
            deadline.Check();
        }

        var markdown = MarkdownNormaliser.Normalise(string.Join("\n\n", parts));
        return MarkdownNormaliser.EnsureTitleHeading(markdown, planned.Title);
    }

    // --sandbox: pandoc reads the page and nothing else, whatever the page names: no address, no other file.
    internal static string[] PandocArguments(string path, string filter) =>
        ["--sandbox", "--lua-filter", filter, "--from", "html", "--to", "gfm-raw_html", "--wrap=none", path];

    internal const string NoTitles = "function Image(el) el.title = \"\" return el end\nfunction Link(el) el.title = \"\" return el end\n";

    // pandoc opens a code block with backticks and never with tildes, so a line of its output that starts with three
    // tildes is struck-out text that begins with one ("~~~/old~~ is gone", "~~~~~ x"). Every reader of Markdown would
    // take it for the start of a code block, and the rest of the chapter for code; the first tilde is escaped.
    internal static string NoTildeFences(string markdown)
    {
        if (!markdown.Contains("~~~", StringComparison.Ordinal))
        {
            return markdown;
        }

        var lines = markdown.Split('\n');
        var fence = default(MarkdownFence);
        for (var i = 0; i < lines.Length; i++)
        {
            if (!fence.IsOpen && TildeStart().Match(lines[i]) is { Success: true } start)
            {
                lines[i] = lines[i].Insert(start.Length - 3, "\\");
            }
            else
            {
                fence.Read(lines[i]);
            }
        }

        return string.Join('\n', lines);
    }

    // Behind what a list or a quotation writes in front of a line, as MarkdownFence reads it.
    [GeneratedRegex(@"^(?:[ \t>]|(?:[-*+]|\d{1,9}[.)]) )*~~~", RegexOptions.None, BookText.MatchTimeout)]
    private static partial Regex TildeStart();

    // The file a page names as a picture, when it is a file of the unpacked book.
    internal static string? PictureFile(string scratch, string folder, string source) =>
        PathInside(scratch, Path.Combine(folder, source)) is { } file && File.Exists(file) ? file : null;

    /// <summary>
    /// The file for a spine entry, or null when the name leads out of the extracted book: a backslash or a drive
    /// letter in a manifest href is a path on Windows, and the document is rewritten in place.
    /// </summary>
    internal static string? PathInside(string root, string document)
    {
        var rootPath = Path.GetFullPath(root);
        var path = Path.GetFullPath(Path.Combine(rootPath, document));
        return path.StartsWith(rootPath + Path.DirectorySeparatorChar, StringComparison.Ordinal) ? path : null;
    }

    private async Task<string> PandocVersionAsync(string pandoc, CancellationToken cancellationToken)
    {
        var result = await runner.RunAsync(pandoc, ["--version"], null, TimeSpan.FromSeconds(30), cancellationToken).ConfigureAwait(false);
        var firstLine = result.StandardOutput.Split('\n', 2)[0].Trim();
        return firstLine.StartsWith("pandoc ", StringComparison.OrdinalIgnoreCase) ? firstLine[7..] : firstLine;
    }

    internal static async Task<string> HashAsync(string path, CancellationToken cancellationToken)
    {
        await using var stream = File.OpenRead(path);
        var hash = await SHA256.HashDataAsync(stream, cancellationToken).ConfigureAwait(false);
        return Convert.ToHexStringLower(hash);
    }

    private static partial class Log
    {
        [LoggerMessage(Level = LogLevel.Information, Message = "{Slug}: chapter {Ordinal} \"{Title}\" written ({Tokens} tokens)")]
        public static partial void ChapterWritten(ILogger logger, string slug, int ordinal, string title, int tokens);

        [LoggerMessage(Level = LogLevel.Warning, Message = "{Slug}: chapter {Ordinal} has {Count} table(s) that Markdown cannot hold; \"[TABLE]\" stands in their place")]
        public static partial void TablesLost(ILogger logger, string slug, int ordinal, int count);

        [LoggerMessage(Level = LogLevel.Warning, Message = "{Slug}: the EPUB has no usable table of contents; chapters come from the first heading of each document ({Count} found)")]
        public static partial void NoTableOfContents(ILogger logger, string slug, int count);

        [LoggerMessage(Level = LogLevel.Warning, Message = "{Slug}: the EPUB declares no language; using {Language} from the text (en when undecided). Set language in book.json if that is wrong")]
        public static partial void LanguageGuessed(ILogger logger, string slug, string language);
    }
}
