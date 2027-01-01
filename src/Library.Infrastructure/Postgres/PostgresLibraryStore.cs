using Dapper;
using Library.Core.Abstractions;
using Library.Core.Model;
using Npgsql;
using Pgvector;

namespace Library.Infrastructure.Postgres;

internal sealed class PostgresLibraryStore(NpgsqlDataSource dataSource) : ILibraryStore
{
    private const string BookColumns = """
        id AS Id, slug AS Slug, title AS Title, authors AS Authors, year AS Year, language AS Language,
        source_sha256 AS SourceSha256, embed_model AS EmbedModel, chunker_ver AS ChunkerVersion, indexed_at AS IndexedAt,
        description AS Description, summary AS Summary, tags AS Tags, summary_embed_model AS SummaryEmbedModel
        """;

    public async Task<Book?> GetBookAsync(string slug, CancellationToken cancellationToken)
    {
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        var row = await connection.QuerySingleOrDefaultAsync<BookRow>(
            new CommandDefinition($"SELECT {BookColumns} FROM book WHERE slug = @slug", new { slug }, cancellationToken: cancellationToken)).ConfigureAwait(false);
        return row?.ToBook();
    }

    public async Task<IReadOnlyList<Book>> ListBooksAsync(string? query, string? tag, CancellationToken cancellationToken)
    {
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        var pattern = string.IsNullOrWhiteSpace(query) ? null : "%" + query.Trim() + "%";
        var tagValue = string.IsNullOrWhiteSpace(tag) ? null : tag.Trim().ToLowerInvariant();
        var rows = await connection.QueryAsync<BookRow>(new CommandDefinition(
            $"""
            SELECT {BookColumns} FROM book
            WHERE (@pattern IS NULL OR title ILIKE @pattern OR slug ILIKE @pattern
                   OR EXISTS (SELECT 1 FROM unnest(authors) a WHERE a ILIKE @pattern))
              AND (@tagValue IS NULL OR @tagValue = ANY(tags))
            ORDER BY title, slug
            """,
            new { pattern, tagValue },
            cancellationToken: cancellationToken)).ConfigureAwait(false);
        return rows.Select(r => r.ToBook()).ToList();
    }

    public async Task<IReadOnlyList<TocEntry>> GetTocAsync(string slug, CancellationToken cancellationToken)
    {
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        var rows = await connection.QueryAsync<TocRow>(new CommandDefinition(
            """
            SELECT ch.ordinal AS Ordinal, ch.title AS Title, ch.tokens AS Tokens, ch.skip AS Skip, ch.number AS Number,
                   (SELECT count(*) FROM chunk c WHERE c.chapter_id = ch.id) AS ChunkCount
            FROM chapter ch JOIN book b ON b.id = ch.book_id
            WHERE b.slug = @slug
            ORDER BY ch.ordinal
            """,
            new { slug },
            cancellationToken: cancellationToken)).ConfigureAwait(false);
        return rows.Select(r => new TocEntry(r.Ordinal, r.Title, r.Tokens, (int)r.ChunkCount, r.Skip, r.Number)).ToList();
    }

    public async Task<int> UpsertBookAsync(BookMetadata book, CancellationToken cancellationToken)
    {
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        return await connection.ExecuteScalarAsync<int>(new CommandDefinition(
            """
            INSERT INTO book (slug, title, authors, year, language, source_sha256, description)
            VALUES (@Slug, @Title, @Authors, @Year, @Language, @SourceSha256, @Description)
            ON CONFLICT (slug) DO UPDATE SET
              title = EXCLUDED.title, authors = EXCLUDED.authors, year = EXCLUDED.year,
              language = EXCLUDED.language, source_sha256 = EXCLUDED.source_sha256,
              description = COALESCE(EXCLUDED.description, book.description)
            RETURNING id
            """,
            new { book.Slug, book.Title, Authors = book.Authors.ToArray(), book.Year, book.Language, book.SourceSha256, book.Description },
            cancellationToken: cancellationToken)).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<ChunkHash>> GetChunkHashesAsync(int bookId, CancellationToken cancellationToken)
    {
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        var rows = await connection.QueryAsync<ChunkHashRow>(new CommandDefinition(
            """
            SELECT c.id AS Id, ch.ordinal AS Chapter, c.content_sha256 AS ContentSha256, c.lang::text AS TextSearchConfig
            FROM chunk c JOIN chapter ch ON ch.id = c.chapter_id
            WHERE ch.book_id = @bookId
            """,
            new { bookId },
            cancellationToken: cancellationToken)).ConfigureAwait(false);
        return rows.Select(r => new ChunkHash(r.Id, r.Chapter, r.ContentSha256, r.TextSearchConfig)).ToList();
    }

    public async Task<IReadOnlyDictionary<string, ReadOnlyMemory<float>>> GetEmbeddingsAsync(IReadOnlyList<string> ids, CancellationToken cancellationToken)
    {
        if (ids.Count == 0)
        {
            return new Dictionary<string, ReadOnlyMemory<float>>();
        }

        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        var rows = await connection.QueryAsync<EmbeddingRow>(new CommandDefinition(
            "SELECT id AS Id, embedding AS Embedding FROM chunk WHERE id = ANY(@ids)",
            new { ids = ids.ToArray() },
            cancellationToken: cancellationToken)).ConfigureAwait(false);
        return rows.ToDictionary(r => r.Id, r => (ReadOnlyMemory<float>)HalfVectors.ToFloats(r.Embedding), StringComparer.Ordinal);
    }

    public async Task ReplaceChapterAsync(int bookId, Chapter chapter, IReadOnlyList<EmbeddedChunk> chunks, string textSearchConfig, CancellationToken cancellationToken)
    {
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);

        var chapterId = await connection.ExecuteScalarAsync<int>(new CommandDefinition(
            """
            INSERT INTO chapter (book_id, ordinal, title, path, tokens, skip)
            VALUES (@bookId, @Ordinal, @Title, @Path, @Tokens, @Skip)
            ON CONFLICT (book_id, ordinal) DO UPDATE SET
              title = EXCLUDED.title, path = EXCLUDED.path, tokens = EXCLUDED.tokens, skip = EXCLUDED.skip
            RETURNING id
            """,
            new { bookId, chapter.Ordinal, chapter.Title, chapter.Path, chapter.Tokens, chapter.Skip },
            transaction,
            cancellationToken: cancellationToken)).ConfigureAwait(false);

        await connection.ExecuteAsync(new CommandDefinition(
            "DELETE FROM chunk WHERE chapter_id = @chapterId", new { chapterId }, transaction, cancellationToken: cancellationToken)).ConfigureAwait(false);

        if (chunks.Count > 0)
        {
            await using var batch = new NpgsqlBatch(connection, transaction);
            foreach (var (chunk, embedding) in chunks)
            {
                var command = new NpgsqlBatchCommand(
                    """
                    INSERT INTO chunk (id, chapter_id, ordinal, heading_path, content, tokens, content_sha256, embedding, lang)
                    VALUES ($1, $2, $3, $4, $5, $6, $7, $8, $9::regconfig)
                    """);
                command.Parameters.Add(new NpgsqlParameter { Value = chunk.Id });
                command.Parameters.Add(new NpgsqlParameter { Value = chapterId });
                command.Parameters.Add(new NpgsqlParameter { Value = chunk.Ordinal });
                command.Parameters.Add(new NpgsqlParameter { Value = chunk.HeadingPath });
                command.Parameters.Add(new NpgsqlParameter { Value = chunk.Content });
                command.Parameters.Add(new NpgsqlParameter { Value = chunk.Tokens });
                command.Parameters.Add(new NpgsqlParameter { Value = chunk.ContentSha256 });
                command.Parameters.Add(new NpgsqlParameter { Value = HalfVectors.FromFloats(embedding) });
                command.Parameters.Add(new NpgsqlParameter { Value = textSearchConfig });
                batch.BatchCommands.Add(command);
            }

            await batch.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }

        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task DeleteChaptersExceptAsync(int bookId, IReadOnlyList<int> ordinals, CancellationToken cancellationToken)
    {
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await connection.ExecuteAsync(new CommandDefinition(
            "DELETE FROM chapter WHERE book_id = @bookId AND NOT (ordinal = ANY(@ordinals))",
            new { bookId, ordinals = ordinals.ToArray() },
            cancellationToken: cancellationToken)).ConfigureAwait(false);
    }

    public async Task DeleteChunksAsync(int bookId, CancellationToken cancellationToken)
    {
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await connection.ExecuteAsync(new CommandDefinition(
            """
            DELETE FROM chunk USING chapter WHERE chunk.chapter_id = chapter.id AND chapter.book_id = @bookId;
            UPDATE book SET embed_model = NULL, chunker_ver = NULL, indexed_at = NULL WHERE id = @bookId;
            """,
            new { bookId },
            cancellationToken: cancellationToken)).ConfigureAwait(false);
    }

    public async Task SetBookSummaryAsync(int bookId, string summary, IReadOnlyList<string> tags, ReadOnlyMemory<float> embedding, string embedModel, CancellationToken cancellationToken)
    {
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await connection.ExecuteAsync(new CommandDefinition(
            "UPDATE book SET summary = @summary, tags = @tags, summary_embedding = @embedding, summary_embed_model = @embedModel WHERE id = @bookId",
            new { bookId, summary, tags = tags.ToArray(), embedding = HalfVectors.FromFloats(embedding), embedModel },
            cancellationToken: cancellationToken)).ConfigureAwait(false);
    }

    public async Task<bool> DeleteBookAsync(string slug, CancellationToken cancellationToken)
    {
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        var deleted = await connection.ExecuteAsync(new CommandDefinition(
            "DELETE FROM book WHERE slug = @slug",
            new { slug },
            cancellationToken: cancellationToken)).ConfigureAwait(false);
        return deleted > 0;
    }

    public async Task MarkIndexedAsync(int bookId, string embedModel, int chunkerVersion, CancellationToken cancellationToken)
    {
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await connection.ExecuteAsync(new CommandDefinition(
            "UPDATE book SET embed_model = @embedModel, chunker_ver = @chunkerVersion, indexed_at = now() WHERE id = @bookId",
            new { bookId, embedModel, chunkerVersion },
            cancellationToken: cancellationToken)).ConfigureAwait(false);
    }

    public async Task SetChapterNumbersAsync(int bookId, IReadOnlyDictionary<int, int?> numbers, CancellationToken cancellationToken)
    {
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await connection.ExecuteAsync(new CommandDefinition(
            """
            UPDATE chapter ch SET number = v.number
            FROM unnest(@ordinals, @values) AS v(ordinal, number)
            WHERE ch.book_id = @bookId AND ch.ordinal = v.ordinal AND ch.number IS DISTINCT FROM v.number
            """,
            new { bookId, ordinals = numbers.Keys.ToArray(), values = numbers.Values.ToArray() },
            cancellationToken: cancellationToken)).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<ChunkRecord>> ReadChunksAsync(string slug, int chapter, int? fromOrdinal, int? toOrdinal, CancellationToken cancellationToken)
    {
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        var rows = await connection.QueryAsync<ChunkRow>(new CommandDefinition(
            """
            SELECT c.id AS Id, b.slug AS Book, b.title AS BookTitle, ch.ordinal AS Chapter, c.ordinal AS Ordinal,
                   c.heading_path AS HeadingPath, c.content AS Content, c.tokens AS Tokens,
                   ch.title AS ChapterTitle, ch.number AS ChapterNumber
            FROM chunk c JOIN chapter ch ON ch.id = c.chapter_id JOIN book b ON b.id = ch.book_id
            WHERE b.slug = @slug AND ch.ordinal = @chapter
              AND (@fromOrdinal IS NULL OR c.ordinal >= @fromOrdinal)
              AND (@toOrdinal IS NULL OR c.ordinal <= @toOrdinal)
            ORDER BY c.ordinal
            """,
            new { slug, chapter, fromOrdinal, toOrdinal },
            cancellationToken: cancellationToken)).ConfigureAwait(false);
        return rows.Select(r => new ChunkRecord(r.Id, r.Book, r.BookTitle, r.Chapter, r.Ordinal, r.HeadingPath, r.Content, r.Tokens, r.ChapterTitle, r.ChapterNumber)).ToList();
    }

    public async Task<IReadOnlyList<BookIndexStatus>> GetIndexStatusAsync(CancellationToken cancellationToken)
    {
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        var rows = await connection.QueryAsync<StatusRow>(new CommandDefinition(
            """
            SELECT b.slug AS Slug,
                   (SELECT count(*) FROM chapter ch WHERE ch.book_id = b.id) AS Chapters,
                   (SELECT count(*) FROM chapter ch WHERE ch.book_id = b.id AND NOT ch.skip) AS IndexableChapters,
                   (SELECT count(*) FROM chunk c JOIN chapter ch ON ch.id = c.chapter_id WHERE ch.book_id = b.id) AS Chunks,
                   (SELECT count(*) FROM chapter ch WHERE ch.book_id = b.id AND NOT ch.skip
                      AND NOT EXISTS (SELECT 1 FROM chunk c WHERE c.chapter_id = ch.id)) AS ChaptersWithoutChunks,
                   b.embed_model AS EmbedModel, b.chunker_ver AS ChunkerVersion, b.indexed_at AS IndexedAt
            FROM book b ORDER BY b.slug
            """,
            cancellationToken: cancellationToken)).ConfigureAwait(false);
        return rows.Select(r => new BookIndexStatus(r.Slug, (int)r.Chapters, (int)r.IndexableChapters, (int)r.Chunks, (int)r.ChaptersWithoutChunks, r.EmbedModel, r.ChunkerVersion, r.IndexedAt)).ToList();
    }

    public async Task<IReadOnlyList<ChapterSize>> GetChapterSizesAsync(CancellationToken cancellationToken)
    {
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        var rows = await connection.QueryAsync<ChapterSize>(new CommandDefinition(
            """
            SELECT b.slug AS Slug, ch.ordinal AS Ordinal, ch.tokens AS Tokens, ch.skip AS Skip
            FROM book b JOIN chapter ch ON ch.book_id = b.id
            ORDER BY b.title, b.slug, ch.ordinal
            """,
            cancellationToken: cancellationToken)).ConfigureAwait(false);
        return rows.AsList();
    }

    private sealed class BookRow
    {
        public int Id { get; set; }

        public string Slug { get; set; } = "";

        public string Title { get; set; } = "";

        public string[] Authors { get; set; } = [];

        public int? Year { get; set; }

        public string Language { get; set; } = "en";

        public string SourceSha256 { get; set; } = "";

        public string? EmbedModel { get; set; }

        public int? ChunkerVersion { get; set; }

        public DateTime? IndexedAt { get; set; }

        public string? Description { get; set; }

        public string? Summary { get; set; }

        public string[] Tags { get; set; } = [];

        public string? SummaryEmbedModel { get; set; }

        public Book ToBook() => new(Id, Slug, Title, Authors, Year, Language, SourceSha256, EmbedModel, ChunkerVersion,
            IndexedAt is null ? null : new DateTimeOffset(DateTime.SpecifyKind(IndexedAt.Value, DateTimeKind.Utc)))
        {
            Description = Description,
            Summary = Summary,
            Tags = Tags,
            SummaryEmbedModel = SummaryEmbedModel,
        };
    }

    private sealed class TocRow
    {
        public int Ordinal { get; set; }

        public string Title { get; set; } = "";

        public int Tokens { get; set; }

        public bool Skip { get; set; }

        public int? Number { get; set; }

        public long ChunkCount { get; set; }
    }

    private sealed class ChunkHashRow
    {
        public string Id { get; set; } = "";

        public int Chapter { get; set; }

        public string ContentSha256 { get; set; } = "";

        public string TextSearchConfig { get; set; } = "";
    }

    private sealed class EmbeddingRow
    {
        public string Id { get; set; } = "";

        public HalfVector Embedding { get; set; } = new(Array.Empty<Half>());
    }

    private sealed class ChunkRow
    {
        public string Id { get; set; } = "";

        public string Book { get; set; } = "";

        public string BookTitle { get; set; } = "";

        public int Chapter { get; set; }

        public int Ordinal { get; set; }

        public string HeadingPath { get; set; } = "";

        public string Content { get; set; } = "";

        public int Tokens { get; set; }

        public string ChapterTitle { get; set; } = "";

        public int? ChapterNumber { get; set; }
    }

    private sealed class StatusRow
    {
        public string Slug { get; set; } = "";

        public long Chapters { get; set; }

        public long IndexableChapters { get; set; }

        public long Chunks { get; set; }

        public long ChaptersWithoutChunks { get; set; }

        public string? EmbedModel { get; set; }

        public int? ChunkerVersion { get; set; }

        public DateTime? IndexedAt { get; set; }
    }
}
