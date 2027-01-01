using Library.Core.Abstractions;
using Library.Core.Model;
using Microsoft.Extensions.Logging;

namespace Library.Infrastructure.Conversion.Pdf;

public enum ResplitOutcome
{
    Recut,
    Unchanged,
    Planned,
    NoMarkerOutput,
    Failed,
}

/// <param name="Detail">How the chapters changed, or why the book could not be cut again.</param>
public sealed record ResplitReport(string Slug, ResplitOutcome Outcome, int ChaptersBefore, int ChaptersAfter, string? Detail = null, IReadOnlyList<string>? Warnings = null);

/// <summary>
/// Cuts a PDF book into chapters again from marker's output, which every conversion keeps beside the chapters, with
/// the splitter of this version: seconds where a conversion takes minutes. The book's own details come from its
/// <c>book.json</c> as it stands, so what a person corrected there stays. A book whose chapters come out the same
/// is not touched.
/// </summary>
public sealed partial class PdfResplitter(ITokenCounter tokens, ILogger<PdfResplitter> logger)
{
    public async Task<IReadOnlyList<ResplitReport>> ResplitAsync(string markdownRoot, IReadOnlyList<string>? slugs, bool dryRun, CancellationToken cancellationToken)
    {
        var books = BookManifestFile.Enumerate(markdownRoot).ToList();
        var reports = new List<ResplitReport>();
        foreach (var slug in slugs ?? [])
        {
            var named = books.FirstOrDefault(b => string.Equals(b.Manifest.Book.Slug, slug, StringComparison.OrdinalIgnoreCase));
            if (named.Manifest is null)
            {
                reports.Add(new ResplitReport(slug, ResplitOutcome.Failed, 0, 0, "no such book under md/"));
            }
            else if (named.Manifest.Format != BookFormat.Pdf)
            {
                reports.Add(new ResplitReport(slug, ResplitOutcome.Failed, named.Manifest.Chapters.Count, 0, "not a PDF; an EPUB is cut again with convert --force"));
            }
        }

        foreach (var (directory, manifest) in books.Where(b => b.Manifest.Format == BookFormat.Pdf))
        {
            if (slugs?.Contains(manifest.Book.Slug, StringComparer.OrdinalIgnoreCase) == false)
            {
                continue;
            }

            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                reports.Add(await ResplitBookAsync(markdownRoot, directory, manifest, dryRun, cancellationToken).ConfigureAwait(false));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or System.Text.RegularExpressions.RegexMatchTimeoutException)
            {
                Log.Failed(logger, ex, manifest.Book.Slug);
                reports.Add(new ResplitReport(manifest.Book.Slug, ResplitOutcome.Failed, manifest.Chapters.Count, 0, $"{ex.GetType().Name}: {ex.Message}"));
            }
        }

        return reports;
    }

    private async Task<ResplitReport> ResplitBookAsync(string markdownRoot, string directory, BookManifest manifest, bool dryRun, CancellationToken cancellationToken)
    {
        var slug = manifest.Book.Slug;
        var markerFile = Path.Combine(directory, PdfChapterFiles.MarkerMarkdown);
        if (!File.Exists(markerFile))
        {
            return new ResplitReport(slug, ResplitOutcome.NoMarkerOutput, manifest.Chapters.Count, 0, $"no {PdfChapterFiles.MarkerMarkdown} beside the chapters; convert the PDF again with --force");
        }

        var files = PdfChapterFiles.Cut(slug, await File.ReadAllTextAsync(markerFile, cancellationToken).ConfigureAwait(false), tokens);
        if (files.Count == 0)
        {
            return new ResplitReport(slug, ResplitOutcome.Failed, manifest.Chapters.Count, 0, $"{PdfChapterFiles.MarkerMarkdown} has no text");
        }

        var chapters = files.Select(f => f.Chapter).ToList();
        if (await SameAsync(directory, manifest, files, cancellationToken).ConfigureAwait(false))
        {
            return new ResplitReport(slug, ResplitOutcome.Unchanged, manifest.Chapters.Count, chapters.Count);
        }

        var detail = Describe(manifest.Chapters, chapters);
        if (dryRun)
        {
            return new ResplitReport(slug, ResplitOutcome.Planned, manifest.Chapters.Count, chapters.Count, detail);
        }

        // The note about the language was the conversion's: it read the whole text once, and nothing here reads it again.
        var undecided = manifest.Warnings?.Contains(ConversionWarnings.LanguageUndecided(manifest.Book.Language)) == true ? manifest.Book.Language : null;
        var warnings = PdfChapterFiles.Warnings(chapters, undecided);
        // Under the folder's name: the slug in book.json is what somebody may have written there, and is not a path.
        var output = BookOutput.Stage(markdownRoot, Path.GetFileName(directory));
        try
        {
            var old = manifest.Chapters.Select(c => c.RelativePath).Append(BookManifestFile.FileName).ToHashSet(StringComparer.OrdinalIgnoreCase);
            CopyExcept(directory, output, old);
            foreach (var (chapter, content) in files)
            {
                await File.WriteAllTextAsync(Path.Combine(output, chapter.RelativePath), content, cancellationToken).ConfigureAwait(false);
            }

            BookManifestFile.Write(output, manifest with { ConvertedAt = DateTimeOffset.UtcNow, Chapters = chapters, Warnings = warnings });
            BookOutput.Commit(output, directory);
        }
        finally
        {
            BookOutput.Discard(output);
        }

        Log.Recut(logger, slug, manifest.Chapters.Count, chapters.Count);
        return new ResplitReport(slug, ResplitOutcome.Recut, manifest.Chapters.Count, chapters.Count, detail, warnings);
    }

    private static async Task<bool> SameAsync(string directory, BookManifest manifest, List<(ConvertedChapter Chapter, string Content)> files, CancellationToken cancellationToken)
    {
        if (!manifest.Chapters.SequenceEqual(files.Select(f => f.Chapter)))
        {
            return false;
        }

        foreach (var (chapter, content) in files)
        {
            var path = Path.Combine(directory, chapter.RelativePath);
            if (!File.Exists(path) || !string.Equals(await File.ReadAllTextAsync(path, cancellationToken).ConfigureAwait(false), content, StringComparison.Ordinal))
            {
                return false;
            }
        }

        return true;
    }

    private static string Describe(IReadOnlyList<ConvertedChapter> before, List<ConvertedChapter> after)
    {
        if (before.Count != after.Count)
        {
            return $"{before.Count} chapters become {after.Count}";
        }

        var titles = before.Select(c => (c.Ordinal, c.Title)).ToHashSet();
        var added = after.Count(c => !titles.Contains((c.Ordinal, c.Title)));
        if (added > 0)
        {
            return $"{added} of {after.Count} chapters are numbered or named differently";
        }

        var searched = before.Where(c => !c.SkipIndex).Select(c => c.Ordinal).ToHashSet();
        var flipped = after.Count(c => searched.Contains(c.Ordinal) == c.SkipIndex);
        return flipped > 0
            ? $"{flipped} of {after.Count} chapters change between searched and not searched"
            : $"the same {after.Count} chapters, with text that differs";
    }

    private static void CopyExcept(string from, string to, HashSet<string> topLevelFiles)
    {
        foreach (var file in Directory.EnumerateFiles(from))
        {
            if (!topLevelFiles.Contains(Path.GetFileName(file)))
            {
                File.Copy(file, Path.Combine(to, Path.GetFileName(file)));
            }
        }

        foreach (var folder in Directory.EnumerateDirectories(from))
        {
            var target = Directory.CreateDirectory(Path.Combine(to, Path.GetFileName(folder))).FullName;
            foreach (var file in Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories))
            {
                var copy = Path.Combine(target, Path.GetRelativePath(folder, file));
                Directory.CreateDirectory(Path.GetDirectoryName(copy)!);
                File.Copy(file, copy);
            }
        }
    }

    private static partial class Log
    {
        [LoggerMessage(Level = LogLevel.Information, Message = "{Slug}: cut again from marker's output, {Before} chapters before and {After} now")]
        public static partial void Recut(ILogger logger, string slug, int before, int after);

        [LoggerMessage(Level = LogLevel.Warning, Message = "{Slug}: not cut again")]
        public static partial void Failed(ILogger logger, Exception exception, string slug);
    }
}
