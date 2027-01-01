using System.ComponentModel;
using Library.Core.Abstractions;
using Library.Core.Model;
using Library.Core.Search;
using Library.Infrastructure;
using Library.Infrastructure.Configuration;
using Library.Infrastructure.Indexing;
using Library.Infrastructure.Search;
using Microsoft.Extensions.Options;
using ModelContextProtocol;
using ModelContextProtocol.Server;

namespace Library.Mcp.Tools;

/// <summary>
/// The five tools. Descriptions are written for the calling model: what the tool is for, what to pass, and what to do next.
/// Domain errors become <see cref="McpException"/> so the model reads the reason and the suggestions instead of a generic failure.
/// </summary>
[McpServerToolType]
internal sealed class LibraryTools(SearchService search, SectionReader reader, RelatedPassages related, ILibraryStore store, IOptions<LibraryOptions> library)
{
    public const int MaxTopK = 20;
    public const int DefaultSectionTokens = 6_000;
    public const int MaxSectionTokens = 30_000;

    [McpServerTool(Name = "search_library", ReadOnly = true, Idempotent = true, UseStructuredContent = true)]
    [Description("Search the private book library and get the best-matching passages with their location. For a conceptual question on a subject the library covers (the server instructions list the subjects by group; library://index lists the books) call it before any web search or answer from memory; for current facts, versions and news the web is the right source. Hits are capped at a few per book so several books get a say; booksMatched lists every book that had a candidate, best first, so a follow-up search can be restricted with books. Then call read_section with a hit's book, chapter and chunk to read the full text around it. Cite a hit with its citation: chapter is the hit's address, which is not always the chapter number printed in the book. confidence says how well the best hit answers the query: low means the library probably does not cover it, so say so or use another source rather than stretch a weak passage. reranked false means the reranker did not answer: the order is rougher and the scores are not comparable. A hit's url, when present, opens the passage in the library's web UI for the person you are answering.")]
    public async Task<SearchResponse> SearchLibrary(
        [Description("The question or topic, in natural language; code and notation can be part of it. Quoted phrases and -word exclusions are honoured, so quote a command-line flag that is to be found: \"-deadlock\".")] string query,
        [Description("Number of hits to return, 1 to 20. Default 8.")] int topK = 8,
        [Description("Restrict to these book slugs (from list_books). Omit to search every book.")] string[]? books = null,
        [Description("hybrid (default: dense + lexical, reranked), dense (meaning only) or lexical (exact words only).")] string mode = "hybrid",
        [Description("Restrict to the books carrying this subject tag (the server instructions list the tags in use). With books, only the books that are in both.")] string? tag = null,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(query))
        {
            throw new McpException("query must not be empty");
        }

        if (topK is < 1 or > MaxTopK)
        {
            throw new McpException($"topK must be between 1 and {MaxTopK}");
        }

        if (!Enum.TryParse<SearchMode>(mode, ignoreCase: true, out var parsed))
        {
            throw new McpException("mode must be hybrid, dense or lexical");
        }

        if (parsed == SearchMode.Lexical && LexicalQuery.Prepare(query) is null)
        {
            throw new McpException("The query has no word to look up: lexical search matches words, not operators or single letters. Name what the notation means in words, or use mode = \"hybrid\", which also searches by meaning.");
        }

        SearchOutcome outcome;
        try
        {
            outcome = await Domain(() => search.SearchWithBooksAsync(new SearchRequest(query, topK, books, parsed, Tag: string.IsNullOrWhiteSpace(tag) ? null : tag), cancellationToken)).ConfigureAwait(false);
        }
        catch (Exception ex) when (parsed != SearchMode.Lexical
            && (ex is HttpRequestException
                || (ex is OperationCanceledException && !cancellationToken.IsCancellationRequested)
                || ServiceOutage.Identify(ex, cancellationToken) == ServiceOutage.ModelServer))
        {
            // Only the embedding call is left to fail this way: the reranker already falls back inside SearchService.
            throw new McpException("The embedding server is unavailable, so dense and hybrid search cannot run right now. Retry with mode = \"lexical\", which needs no model.", ex);
        }

        return new SearchResponse(query, parsed.ToString().ToLowerInvariant(), outcome.Hits, outcome.BooksMatched, outcome.Reranked, outcome.Confidence);
    }

    [McpServerTool(Name = "find_related", ReadOnly = true, Idempotent = true, UseStructuredContent = true)]
    [Description("Find the passages nearest in meaning to one passage of the library: what the other books say about the same thing. Give book, chapter and chunk (the chunkOrdinal) of a search hit. Hits come from other books unless sameBook is true, at most a few per book, nearest first, with score as cosine similarity (1 is the same text); read them with read_section and cite them like search hits. Use it to compare sources or to widen an answer beyond one book; it needs no query.")]
    public async Task<RelatedResponse> FindRelated(
        [Description("Book slug of the passage, as in a search hit.")] string book,
        [Description("Chapter of the passage: chapter of a search hit.")] int chapter,
        [Description("Chunk of the passage: chunkOrdinal of a search hit.")] int chunk,
        [Description("Number of passages to return, 1 to 20. Default 5.")] int topK = 5,
        [Description("True also returns passages from the same book. Default false: other books only.")] bool sameBook = false,
        CancellationToken cancellationToken = default)
    {
        if (topK is < 1 or > MaxTopK)
        {
            throw new McpException($"topK must be between 1 and {MaxTopK}");
        }

        var outcome = await Domain(() => related.FindAsync(book, chapter, chunk, topK, sameBook, cancellationToken)).ConfigureAwait(false);
        return new RelatedResponse(outcome.Source.Book, outcome.Source.Chapter, outcome.Source.ChunkOrdinal, outcome.Source.Citation, outcome.Hits);
    }

    [McpServerTool(Name = "read_section", ReadOnly = true, Idempotent = true, UseStructuredContent = true)]
    [Description("Read the Markdown text of a chapter, or of a chunk range inside it, from the library. Give book and chapter from a search hit or get_toc; add fromChunk/toChunk to read around a hit, or headingPath to read one section by its heading. Long chapters are cut at maxTokens and truncatedAtChunk tells where to continue. A chapter that get_toc marks skip (a preface, the references, the index) is read the same way, although search never returns it.")]
    public async Task<Section> ReadSection(
        [Description("Book slug, as returned by search_library or list_books.")] string book,
        [Description("Chapter ordinal: chapter of a search hit, or ordinal from get_toc.")] int chapter,
        [Description("First chunk ordinal to include. Omit for the start of the chapter.")] int? fromChunk = null,
        [Description("Last chunk ordinal to include. Omit for the end of the chapter.")] int? toChunk = null,
        [Description("Read only the contiguous run of chunks whose heading path contains this text (case-insensitive).")] string? headingPath = null,
        [Description("Token budget for the returned text, 1 to 30000. Default 6000.")] int maxTokens = DefaultSectionTokens,
        CancellationToken cancellationToken = default)
    {
        if (maxTokens is < 1 or > MaxSectionTokens)
        {
            throw new McpException($"maxTokens must be between 1 and {MaxSectionTokens}");
        }

        return await Domain(() => reader.ReadAsync(book, chapter, fromChunk, toChunk, headingPath, maxTokens, cancellationToken)).ConfigureAwait(false);
    }

    [McpServerTool(Name = "get_toc", ReadOnly = true, Idempotent = true, UseStructuredContent = true)]
    [Description("List the chapters of one book with ordinal, title, token count, chunk count and a one-line summary where the library has one. Use it to pick a chapter for read_section, which takes the ordinal, or to see how a book is organised; number is the chapter number printed in the book, null where the book gives none. Chapters marked skip (front matter, references, index) are kept out of search; read_section still reads them.")]
    public async Task<TocResponse> GetToc(
        [Description("Book slug, as returned by list_books.")] string book,
        CancellationToken cancellationToken = default)
    {
        var found = await Domain(() => BookLookup.RequireAsync(store, book, cancellationToken)).ConfigureAwait(false);
        var toc = await store.GetTocAsync(found.Slug, cancellationToken).ConfigureAwait(false);

        // The book page generate-index writes is the one place chapter summaries are kept.
        var page = Path.Combine(library.Value.DataRoot, BookPage.RelativePath(found.Slug));
        IReadOnlyDictionary<int, string> summaries = new Dictionary<int, string>();
        try
        {
            if (File.Exists(page))
            {
                summaries = BookPage.ReadSummaries(await File.ReadAllTextAsync(page, cancellationToken).ConfigureAwait(false), toc);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // The chapters are the answer; a page that is being written or cannot be read only costs the summaries.
        }

        return new TocResponse(found.Slug, found.Title, toc.Select(c => new TocChapter(c.Ordinal, c.Title, c.Tokens, c.ChunkCount, c.Skip, c.Number, summaries.GetValueOrDefault(c.Ordinal))).ToList());
    }

    [McpServerTool(Name = "list_books", ReadOnly = true, Idempotent = true, UseStructuredContent = true)]
    [Description("List the books in the library with slug, title, authors, year, subject tags, a short summary and when each was indexed. Call it to learn the slugs that search_library, get_toc and read_section take, to find the books on one subject (tag), or to check whether a book is in the library at all.")]
    public async Task<IReadOnlyList<BookSummary>> ListBooks(
        [Description("Optional case-insensitive substring matched against title and authors.")] string? query = null,
        [Description("Optional subject tag; only books carrying it are returned. The server instructions list the tags in use.")] string? tag = null,
        CancellationToken cancellationToken = default)
    {
        var books = await store.ListBooksAsync(string.IsNullOrWhiteSpace(query) ? null : query, string.IsNullOrWhiteSpace(tag) ? null : tag, cancellationToken).ConfigureAwait(false);
        // One query for the chapters of every book: a table of contents per book was a query per book on each call.
        var chapters = (await store.GetChapterSizesAsync(cancellationToken).ConfigureAwait(false))
            .Where(c => !c.Skip)
            .GroupBy(c => c.Slug, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.Count(), StringComparer.Ordinal);
        return books
            .Select(b => new BookSummary(b.Slug, b.Title, b.Authors, b.Year, b.Language, b.Tags, b.Summary, chapters.GetValueOrDefault(b.Slug), b.IndexedAt))
            .ToList();
    }

    /// <summary>Unknown slug or chapter: the message already names the nearest slugs or the valid chapter range.</summary>
    private static async Task<T> Domain<T>(Func<Task<T>> action)
    {
        try
        {
            return await action().ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is UnknownBookException or UnknownChapterException or UnknownTagException or ArgumentException)
        {
            throw new McpException(ex.Message, ex);
        }
    }
}

/// <param name="BooksMatched">Every book with a candidate in the reranked pool, best score first, including books whose hits were cut by the per-book cap.</param>
/// <param name="Confidence">high, medium or low; null when not reranked or nothing was found.</param>
public sealed record SearchResponse(string Query, string Mode, IReadOnlyList<SearchHit> Hits, IReadOnlyList<BookMatch> BooksMatched, bool Reranked, string? Confidence);

/// <param name="Citation">The passage that was asked about, cited as a search hit cites it.</param>
public sealed record RelatedResponse(string Book, int Chapter, int Chunk, string Citation, IReadOnlyList<SearchHit> Hits);

public sealed record TocResponse(string Book, string Title, IReadOnlyList<TocChapter> Chapters);

/// <param name="Summary">One line from <c>generate-index</c>; null until it has run for the book, and for a chapter kept out of search.</param>
public sealed record TocChapter(int Ordinal, string Title, int Tokens, int ChunkCount, bool Skip, int? Number, string? Summary);

public sealed record BookSummary(string Slug, string Title, IReadOnlyList<string> Authors, int? Year, string Language, IReadOnlyList<string> Tags, string? Summary, int Chapters, DateTimeOffset? IndexedAt);
