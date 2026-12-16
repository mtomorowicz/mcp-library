using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Library.Core.Abstractions;
using Library.Core.Model;
using Library.Infrastructure.Configuration;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Library.Infrastructure.Indexing;

/// <param name="Generated">Chapters whose summary came from the model in this run.</param>
/// <param name="Cached">Chapters whose summary was read from the cache.</param>
/// <param name="Failed">Chapters the model could not summarise; they are listed without a summary.</param>
public sealed record IndexGenerationReport(string Slug, int Chapters, int Generated, int Cached, int Failed, TimeSpan Elapsed);

/// <summary>
/// Writes <c>index/INDEX.md</c>: every indexed book with its chapters and a one-line summary per chapter.
/// Summaries are cached by the hash of the chapter's stored text, so unchanged chapters never hit the model again.
/// </summary>
public sealed partial class IndexGenerator(
    ILibraryStore store,
    IChatCompletionClient chat,
    IOptions<LibraryOptions> library,
    IOptions<SummaryOptions> summaries,
    ILogger<IndexGenerator> logger)
{
    public const string RelativePath = "index/INDEX.md";

    public string IndexPath => Path.Combine(library.Value.DataRoot, "index", "INDEX.md");

    private string CacheDirectory => Path.Combine(library.Value.DataRoot, "index", "cache");

    public async Task<IReadOnlyList<IndexGenerationReport>> GenerateAsync(string? slug, bool force, CancellationToken cancellationToken)
    {
        if (!summaries.Value.IsConfigured)
        {
            throw new InvalidOperationException("Summaries:BaseUrl is not configured; set LITELLM_URL and LITELLM_MODEL to generate the index");
        }

        var books = (await store.ListBooksAsync(null, cancellationToken).ConfigureAwait(false))
            .Where(b => b.IndexedAt is not null)
            .Where(b => slug is null || string.Equals(b.Slug, slug, StringComparison.OrdinalIgnoreCase))
            .ToList();
        if (books.Count == 0)
        {
            return [];
        }

        Directory.CreateDirectory(CacheDirectory);
        var reports = new List<IndexGenerationReport>();
        var sections = new List<string>();
        foreach (var book in books)
        {
            var (report, section) = await SummariseBookAsync(book, force, cancellationToken).ConfigureAwait(false);
            reports.Add(report);
            sections.Add(section);
        }

        // Only the requested book is regenerated, but the file always covers the whole shelf.
        if (slug is not null)
        {
            foreach (var other in (await store.ListBooksAsync(null, cancellationToken).ConfigureAwait(false)).Where(b => b.IndexedAt is not null && !books.Contains(b)))
            {
                sections.Add((await SummariseBookAsync(other, force: false, cancellationToken).ConfigureAwait(false)).Section);
            }
        }

        await WriteIndexAsync(sections, cancellationToken).ConfigureAwait(false);
        return reports;
    }

    private async Task<(IndexGenerationReport Report, string Section)> SummariseBookAsync(Book book, bool force, CancellationToken cancellationToken)
    {
        var started = System.Diagnostics.Stopwatch.GetTimestamp();
        var chapters = (await store.GetTocAsync(book.Slug, cancellationToken).ConfigureAwait(false)).Where(c => !c.Skip).ToList();
        var results = new ChapterSummary?[chapters.Count];
        var options = new ParallelOptions { MaxDegreeOfParallelism = summaries.Value.Concurrency, CancellationToken = cancellationToken };
        await Parallel.ForEachAsync(Enumerable.Range(0, chapters.Count), options, async (i, ct) =>
        {
            results[i] = await SummariseChapterAsync(book, chapters[i], force, ct).ConfigureAwait(false);
        }).ConfigureAwait(false);

        var summariesByOrdinal = results.Select(r => r!).ToList();
        var section = RenderBook(book, chapters, summariesByOrdinal);
        var report = new IndexGenerationReport(
            book.Slug,
            chapters.Count,
            summariesByOrdinal.Count(s => s.Source == SummarySource.Model),
            summariesByOrdinal.Count(s => s.Source == SummarySource.Cache),
            summariesByOrdinal.Count(s => s.Source == SummarySource.Failed),
            System.Diagnostics.Stopwatch.GetElapsedTime(started));
        Log.BookDone(logger, book.Slug, report.Generated, report.Cached, report.Failed);
        return (report, section);
    }

    private async Task<ChapterSummary> SummariseChapterAsync(Book book, TocEntry chapter, bool force, CancellationToken cancellationToken)
    {
        var chunks = await store.ReadChunksAsync(book.Slug, chapter.Ordinal, null, null, cancellationToken).ConfigureAwait(false);
        var hash = ChapterHash(chunks);
        var cachePath = Path.Combine(CacheDirectory, hash + ".txt");
        if (!force && File.Exists(cachePath))
        {
            var cached = (await File.ReadAllTextAsync(cachePath, cancellationToken).ConfigureAwait(false)).Trim();
            if (cached.Length > 0)
            {
                return new ChapterSummary(chapter.Ordinal, cached, SummarySource.Cache);
            }
        }

        try
        {
            var summary = Clean(await chat.CompleteAsync(SystemPrompt(), UserPrompt(book, chapter, chunks), cancellationToken).ConfigureAwait(false));
            await File.WriteAllTextAsync(cachePath, summary + "\n", cancellationToken).ConfigureAwait(false);
            Log.ChapterSummarised(logger, book.Slug, chapter.Ordinal);
            return new ChapterSummary(chapter.Ordinal, summary, SummarySource.Model);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Log.ChapterFailed(logger, ex, book.Slug, chapter.Ordinal);
            return new ChapterSummary(chapter.Ordinal, null, SummarySource.Failed);
        }
    }

    internal static string ChapterHash(IReadOnlyList<ChunkRecord> chunks)
    {
        using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        foreach (var chunk in chunks)
        {
            sha.AppendData(Encoding.UTF8.GetBytes(chunk.Content));
            sha.AppendData("\n"u8);
        }

        return Convert.ToHexStringLower(sha.GetHashAndReset());
    }

    private string SystemPrompt() =>
        "You write one-line chapter summaries for a book index that helps a reader decide which chapter answers a question. " +
        $"Reply with exactly one sentence of at most {summaries.Value.MaxWords} words that names the concrete topics, techniques and tools the chapter covers. " +
        "No preamble, no quotation marks, no Markdown, do not start with 'This chapter'.";

    internal string UserPrompt(Book book, TocEntry chapter, IReadOnlyList<ChunkRecord> chunks)
    {
        var sb = new StringBuilder();
        sb.Append("Book: ").Append(book.Title);
        if (book.Authors.Count > 0)
        {
            sb.Append(" by ").Append(string.Join(", ", book.Authors));
        }

        sb.Append("\nChapter ").Append(chapter.Ordinal).Append(": ").Append(chapter.Title).Append("\n\nSection headings:\n");
        foreach (var heading in chunks.Select(c => c.HeadingPath).Distinct(StringComparer.Ordinal))
        {
            sb.Append("- ").Append(heading).Append('\n');
        }

        sb.Append("\nChapter text");
        var budget = summaries.Value.MaxInputTokens;
        var used = 0;
        var body = new StringBuilder();
        foreach (var chunk in chunks)
        {
            if (used + chunk.Tokens > budget && used > 0)
            {
                sb.Append(" (truncated)");
                break;
            }

            body.Append(chunk.Content.Trim()).Append("\n\n");
            used += chunk.Tokens;
        }

        sb.Append(":\n\n").Append(body);
        return sb.ToString();
    }

    private static string Clean(string reply)
    {
        var line = reply.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).FirstOrDefault(l => l.Length > 0) ?? "";
        line = line.Trim().Trim('"', '“', '”', '\'', '*', '`', '-').Trim();
        return string.Join(' ', line.Split(' ', StringSplitOptions.RemoveEmptyEntries));
    }

    private static string RenderBook(Book book, IReadOnlyList<TocEntry> chapters, IReadOnlyList<ChapterSummary> texts)
    {
        var sb = new StringBuilder();
        var by = book.Authors.Count == 0 ? "" : " — " + string.Join(", ", book.Authors);
        var year = book.Year is null ? "" : string.Create(CultureInfo.InvariantCulture, $" ({book.Year})");
        sb.Append(CultureInfo.InvariantCulture, $"## {book.Title}{by}{year}\n\nslug: `{book.Slug}`\n\n");
        foreach (var chapter in chapters)
        {
            var summary = texts.First(s => s.Ordinal == chapter.Ordinal).Text;
            sb.Append(CultureInfo.InvariantCulture, $"- ch. {chapter.Ordinal}: {chapter.Title}");
            if (summary is not null)
            {
                sb.Append(" — ").Append(summary);
            }

            sb.Append('\n');
        }

        return sb.ToString();
    }

    private async Task WriteIndexAsync(List<string> sections, CancellationToken cancellationToken)
    {
        var sb = new StringBuilder("# Library\n\n");
        sb.Append(CultureInfo.InvariantCulture, $"<!-- generated {DateTimeOffset.UtcNow:yyyy-MM-dd HH:mm} UTC by library-ingest generate-index; {sections.Count} books -->\n\n");
        foreach (var section in sections.OrderBy(s => s, StringComparer.OrdinalIgnoreCase))
        {
            sb.Append(section).Append('\n');
        }

        var path = IndexPath;
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temp = path + ".tmp";
        await File.WriteAllTextAsync(temp, sb.ToString(), new UTF8Encoding(false), cancellationToken).ConfigureAwait(false);
        File.Move(temp, path, overwrite: true);
        Log.IndexWritten(logger, path);
    }

    private enum SummarySource
    {
        Model,
        Cache,
        Failed,
    }

    private sealed record ChapterSummary(int Ordinal, string? Text, SummarySource Source);

    private static partial class Log
    {
        [LoggerMessage(Level = LogLevel.Debug, Message = "{Slug}: chapter {Ordinal} summarised")]
        public static partial void ChapterSummarised(ILogger logger, string slug, int ordinal);

        [LoggerMessage(Level = LogLevel.Warning, Message = "{Slug}: chapter {Ordinal} could not be summarised; listed without a summary")]
        public static partial void ChapterFailed(ILogger logger, Exception exception, string slug, int ordinal);

        [LoggerMessage(Level = LogLevel.Information, Message = "{Slug}: {Generated} summaries generated, {Cached} cached, {Failed} failed")]
        public static partial void BookDone(ILogger logger, string slug, int generated, int cached, int failed);

        [LoggerMessage(Level = LogLevel.Information, Message = "Index written to {Path}")]
        public static partial void IndexWritten(ILogger logger, string path);
    }
}
