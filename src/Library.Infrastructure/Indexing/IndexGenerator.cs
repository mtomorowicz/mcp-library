using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Library.Core.Abstractions;
using Library.Core.Model;
using Library.Infrastructure.Configuration;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Library.Infrastructure.Indexing;

/// <param name="Generated">Chapters whose summary came from the model in this run.</param>
/// <param name="Cached">Chapters whose summary was read from the cache.</param>
/// <param name="Failed">Chapters the model could not summarise; they are listed without a summary.</param>
/// <param name="Entry">Where the book-level summary and tags came from.</param>
public sealed record IndexGenerationReport(string Slug, int Chapters, int Generated, int Cached, int Failed, TimeSpan Elapsed, EntrySource Entry);

public enum EntrySource
{
    Generated,
    Cached,
    Failed,
}

/// <summary>
/// Writes the two-level index: <c>index/INDEX.md</c> with one line per book (summary and tags) and <c>index/books/&lt;slug&gt;.md</c>
/// with the chapters and their one-line summaries. Chapter summaries are cached by the hash of the chapter's stored text and the
/// book entry by the hash of what it was built from, so unchanged books never hit the model again. The book entry is also stored
/// in the database with its embedding, for tag filters and book routing.
/// </summary>
public sealed partial class IndexGenerator(
    ILibraryStore store,
    IChatCompletionClient chat,
    BookSummaryEmbedder bookEmbedder,
    IOptions<LibraryOptions> library,
    IOptions<SummaryOptions> summaries,
    ILogger<IndexGenerator> logger)
{
    public const string RelativePath = "index/INDEX.md";

    /// <summary>The book summary is read in bulk, one line per book; with slug and tags this keeps a line near 70 tokens, so 55 books fit in 4k.</summary>
    public const int EntryMaxWords = 20;

    public string IndexPath => Path.Combine(library.Value.DataRoot, "index", "INDEX.md");

    public string BookPagePath(string slug) => Path.Combine(library.Value.DataRoot, "index", "books", slug + ".md");

    private string CacheDirectory => Path.Combine(library.Value.DataRoot, "index", "cache");

    private string BookCacheDirectory => Path.Combine(CacheDirectory, "books");

    private TagVocabulary? vocabulary;

    public Task<IReadOnlyList<IndexGenerationReport>> GenerateAsync(string? slug, bool force, CancellationToken cancellationToken) =>
        GenerateAsync(slug is null ? null : [slug], force, progress: null, cancellationToken);

    /// <param name="slugs">Only these books are reported on and forced; null for every indexed one.</param>
    /// <param name="progress">Called with a slug and null when its turn comes, and with its report when it is done.</param>
    public async Task<IReadOnlyList<IndexGenerationReport>> GenerateAsync(IReadOnlyCollection<string>? slugs, bool force, Action<string, IndexGenerationReport?>? progress, CancellationToken cancellationToken)
    {
        if (!summaries.Value.IsConfigured)
        {
            throw new InvalidOperationException("Summaries:BaseUrl is not configured; set LITELLM_URL and LITELLM_MODEL to generate the index");
        }

        vocabulary ??= TagVocabulary.Load(summaries.Value.TagsFile);
        var indexed = (await store.ListBooksAsync(null, null, cancellationToken).ConfigureAwait(false)).Where(b => b.IndexedAt is not null).ToList();
        var books = indexed.Where(b => slugs is null || slugs.Contains(b.Slug, StringComparer.OrdinalIgnoreCase)).ToList();
        if (books.Count == 0)
        {
            return [];
        }

        Directory.CreateDirectory(BookCacheDirectory);
        var reports = new List<IndexGenerationReport>();
        var lines = new List<string>();
        foreach (var book in books)
        {
            progress?.Invoke(book.Slug, null);
            var (report, line) = await SummariseBookAsync(book, force, cancellationToken).ConfigureAwait(false);
            reports.Add(report);
            lines.Add(line);
            progress?.Invoke(book.Slug, report);
        }

        // Only the requested books are regenerated, but the shelf file always covers every book. The others come
        // from the database as they are: going through them again meant reading every chunk of the shelf, and a
        // model call for each chapter not summarised yet, whenever one book was added.
        lines.AddRange(indexed.Where(b => !books.Contains(b)).Select(other => BookPage.ShelfLine(other, other.Summary)));

        await WriteIndexAsync(lines, cancellationToken).ConfigureAwait(false);
        return reports;
    }

    /// <summary>Takes a removed book out of the files agents read through <c>library://index</c>; works without a summary model.</summary>
    public async Task ForgetAsync(string slug, CancellationToken cancellationToken)
    {
        // File.Delete accepts a missing file but not a missing folder, and a shelf without a summary model has none.
        foreach (var path in new[] { BookPagePath(slug), Path.Combine(BookCacheDirectory, slug + ".json") }.Where(File.Exists))
        {
            File.Delete(path);
        }

        if (!File.Exists(IndexPath))
        {
            return;
        }

        var lines = (await File.ReadAllTextAsync(IndexPath, cancellationToken).ConfigureAwait(false)).Split('\n');
        var kept = lines.Where(l => !IsShelfLineOf(slug, l)).ToList();
        if (kept.Count == lines.Length)
        {
            return;
        }

        var books = kept.Count(l => l.StartsWith("- ", StringComparison.Ordinal));
        var text = BookCount().Replace(string.Join('\n', kept), string.Create(CultureInfo.InvariantCulture, $"; {books} books -->"), 1);
        await WriteAtomicAsync(IndexPath, text, cancellationToken).ConfigureAwait(false);
    }

    // BookPage.ShelfLine: "- slug [tags] — summary", without the brackets when the book has no tags.
    private static bool IsShelfLineOf(string slug, string line) =>
        line.StartsWith($"- {slug} [", StringComparison.Ordinal) || line.StartsWith($"- {slug} — ", StringComparison.Ordinal);

    [GeneratedRegex(@"; \d+ books -->")]
    private static partial Regex BookCount();

    private async Task<(IndexGenerationReport Report, string Line)> SummariseBookAsync(Book book, bool force, CancellationToken cancellationToken)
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
        var byOrdinal = summariesByOrdinal.Where(s => s.Text is not null).ToDictionary(s => s.Ordinal, s => s.Text!);
        var (entry, source) = await SummariseEntryAsync(book, chapters, byOrdinal, force, cancellationToken).ConfigureAwait(false);
        var current = entry is null ? book : book with { Tags = entry.Tags };

        await WriteAtomicAsync(BookPagePath(book.Slug), BookPage.Render(current, entry?.Summary, chapters, byOrdinal), cancellationToken).ConfigureAwait(false);
        var report = new IndexGenerationReport(
            book.Slug,
            chapters.Count,
            summariesByOrdinal.Count(s => s.Source == SummarySource.Model),
            summariesByOrdinal.Count(s => s.Source == SummarySource.Cache),
            summariesByOrdinal.Count(s => s.Source == SummarySource.Failed),
            System.Diagnostics.Stopwatch.GetElapsedTime(started),
            source);
        Log.BookDone(logger, book.Slug, report.Generated, report.Cached, report.Failed, source);
        return (report, BookPage.ShelfLine(current, entry?.Summary));
    }

    /// <summary>
    /// The book entry is built from the publisher's description, the chapter titles and the chapter summaries; its cache key is the
    /// hash of exactly that input plus the vocabulary, so a changed chapter summary or a new tag list regenerates it.
    /// The database row is brought up to date whenever it differs from the entry, including after an embedding-model switch.
    /// </summary>
    private async Task<(BookEntry? Entry, EntrySource Source)> SummariseEntryAsync(Book book, IReadOnlyList<TocEntry> chapters, IReadOnlyDictionary<int, string> chapterSummaries, bool force, CancellationToken cancellationToken)
    {
        var userPrompt = EntryUserPrompt(book, chapters, chapterSummaries);
        var hash = Sha256(userPrompt + "\n" + string.Join(",", vocabulary!.Tags.Select(t => t.Tag)) + "\n" + EntryMaxWords.ToString(CultureInfo.InvariantCulture));
        var cachePath = Path.Combine(BookCacheDirectory, book.Slug + ".json");
        BookEntry? entry = null;
        var source = EntrySource.Cached;
        if (!force && File.Exists(cachePath))
        {
            try
            {
                var cached = JsonSerializer.Deserialize<BookEntryCache>(await File.ReadAllTextAsync(cachePath, cancellationToken).ConfigureAwait(false), CacheJson);
                if (cached is { Summary.Length: > 0 } && string.Equals(cached.Hash, hash, StringComparison.Ordinal))
                {
                    entry = new BookEntry(cached.Summary, vocabulary.Normalise(cached.Tags ?? []));
                }
            }
            catch (JsonException ex)
            {
                // A cache file cut short by a crash is no cache; it must not stop every later run.
                Log.CacheUnreadable(logger, ex, cachePath);
            }
        }

        if (entry is null)
        {
            try
            {
                entry = ParseEntry(await chat.CompleteAsync(EntrySystemPrompt(), userPrompt, cancellationToken).ConfigureAwait(false));
                await WriteAtomicAsync(cachePath, JsonSerializer.Serialize(new BookEntryCache(hash, entry.Summary, entry.Tags), CacheJson), cancellationToken).ConfigureAwait(false);
                source = EntrySource.Generated;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                Log.EntryFailed(logger, ex, book.Slug);
                return (book.Summary is null ? null : new BookEntry(book.Summary, book.Tags), EntrySource.Failed);
            }
        }

        var stored = string.Equals(book.Summary, entry.Summary, StringComparison.Ordinal)
            && book.Tags.SequenceEqual(entry.Tags, StringComparer.Ordinal)
            && string.Equals(book.SummaryEmbedModel, bookEmbedder.EmbedModel, StringComparison.Ordinal);
        if (!stored)
        {
            await bookEmbedder.StoreAsync(book, entry.Summary, entry.Tags, cancellationToken).ConfigureAwait(false);
        }

        return (entry, source);
    }

    private string EntrySystemPrompt()
    {
        var sb = new StringBuilder();
        sb.Append("You catalogue books for a private technical library that an AI assistant searches. ");
        sb.Append(CultureInfo.InvariantCulture, $"Reply with JSON only, no Markdown fence: {{\"summary\": \"<at most {EntryMaxWords} words: what the book teaches, for whom, and which tools or methods it covers>\", \"tags\": [\"<1 to 4 tags from the list>\"]}}. ");
        sb.Append("Do not start the summary with the title or with 'This book'. Tags, each with what it covers:\n");
        foreach (var tag in vocabulary!.Tags)
        {
            sb.Append("- ").Append(tag.Tag).Append(": ").Append(tag.About).Append('\n');
        }

        return sb.ToString();
    }

    internal static string EntryUserPrompt(Book book, IReadOnlyList<TocEntry> chapters, IReadOnlyDictionary<int, string> chapterSummaries)
    {
        var sb = new StringBuilder();
        sb.Append("Book: ").Append(BookPage.Heading(book)).Append('\n');
        if (!string.IsNullOrWhiteSpace(book.Description))
        {
            sb.Append("\nPublisher's description:\n").Append(book.Description.Trim()).Append('\n');
        }

        sb.Append("\nChapters:\n");
        foreach (var chapter in chapters)
        {
            sb.Append(CultureInfo.InvariantCulture, $"- ch. {chapter.Ordinal}: {chapter.Title}");
            if (chapterSummaries.TryGetValue(chapter.Ordinal, out var summary))
            {
                sb.Append(" — ").Append(summary);
            }

            sb.Append('\n');
        }

        return sb.ToString();
    }

    /// <summary>Tolerates a fenced or prefixed reply: the first balanced object is parsed and unknown tags are dropped.</summary>
    private BookEntry ParseEntry(string reply)
    {
        var start = reply.IndexOf('{', StringComparison.Ordinal);
        var end = reply.LastIndexOf('}');
        if (start < 0 || end <= start)
        {
            throw new FormatException("The model reply holds no JSON object");
        }

        var parsed = JsonSerializer.Deserialize<BookEntryReply>(reply[start..(end + 1)], CacheJson)
            ?? throw new FormatException("Empty JSON object");
        var summary = Clean(parsed.Summary ?? "");
        if (summary.Length == 0)
        {
            throw new FormatException("The model reply has no summary");
        }

        return new BookEntry(summary, vocabulary!.Normalise(parsed.Tags ?? []));
    }

    private static string Sha256(string text) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)));

    private static readonly JsonSerializerOptions CacheJson = new(JsonSerializerDefaults.Web) { WriteIndented = true };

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
            await WriteAtomicAsync(cachePath, summary + "\n", cancellationToken).ConfigureAwait(false);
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

    private async Task WriteIndexAsync(List<string> lines, CancellationToken cancellationToken)
    {
        var sb = new StringBuilder("# Library\n\n");
        sb.Append(CultureInfo.InvariantCulture, $"<!-- generated {DateTimeOffset.UtcNow:yyyy-MM-dd HH:mm} UTC by library-ingest generate-index; {lines.Count} books -->\n\n");
        sb.Append("One line per book: slug [tags] — summary. Title, authors and the chapters with their summaries are at library://index/{slug}; list_books takes a tag.\n\n");
        foreach (var line in lines.OrderBy(l => l, StringComparer.OrdinalIgnoreCase))
        {
            sb.Append(line).Append('\n');
        }

        await WriteAtomicAsync(IndexPath, sb.ToString(), cancellationToken).ConfigureAwait(false);
        Log.IndexWritten(logger, IndexPath);
    }

    private static async Task WriteAtomicAsync(string path, string content, CancellationToken cancellationToken)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temp = path + ".tmp";
        await File.WriteAllTextAsync(temp, content, new UTF8Encoding(false), cancellationToken).ConfigureAwait(false);
        File.Move(temp, path, overwrite: true);
    }

    private enum SummarySource
    {
        Model,
        Cache,
        Failed,
    }

    private sealed record ChapterSummary(int Ordinal, string? Text, SummarySource Source);

    private sealed record BookEntry(string Summary, IReadOnlyList<string> Tags);

    private sealed record BookEntryCache(string Hash, string Summary, IReadOnlyList<string>? Tags);

    private static partial class Log
    {
        [LoggerMessage(Level = LogLevel.Debug, Message = "{Slug}: chapter {Ordinal} summarised")]
        public static partial void ChapterSummarised(ILogger logger, string slug, int ordinal);

        [LoggerMessage(Level = LogLevel.Warning, Message = "{Slug}: chapter {Ordinal} could not be summarised; listed without a summary")]
        public static partial void ChapterFailed(ILogger logger, Exception exception, string slug, int ordinal);

        [LoggerMessage(Level = LogLevel.Warning, Message = "{Slug}: the book summary could not be generated; the previous entry stays")]
        public static partial void EntryFailed(ILogger logger, Exception exception, string slug);

        [LoggerMessage(Level = LogLevel.Information, Message = "{Slug}: {Generated} summaries generated, {Cached} cached, {Failed} failed; book entry {Entry}")]
        public static partial void BookDone(ILogger logger, string slug, int generated, int cached, int failed, EntrySource entry);

        [LoggerMessage(Level = LogLevel.Warning, Message = "The summary cache file {Path} cannot be read; the entry is generated again")]
        public static partial void CacheUnreadable(ILogger logger, Exception exception, string path);

        [LoggerMessage(Level = LogLevel.Information, Message = "Index written to {Path}")]
        public static partial void IndexWritten(ILogger logger, string path);
    }
}
