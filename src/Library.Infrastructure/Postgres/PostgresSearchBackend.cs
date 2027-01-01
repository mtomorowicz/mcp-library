using Dapper;
using Library.Core.Abstractions;
using Library.Core.Model;
using Library.Core.Search;
using Library.Core.Text;
using Library.Infrastructure.Configuration;
using Microsoft.Extensions.Options;
using Npgsql;

namespace Library.Infrastructure.Postgres;

/// <summary>
/// Dense (HNSW, cosine) and lexical (GIN, websearch syntax) candidate lists from one command inside one transaction,
/// so the per-session HNSW settings apply to exactly this query and never leak into the pool.
/// </summary>
internal sealed class PostgresSearchBackend(NpgsqlDataSource dataSource, IOptions<SearchOptions> options) : ISearchBackend
{
    // The book filter is applied inside the index scan; iterative_scan keeps fetching neighbours until the limit
    // is met, otherwise a narrow filter returns far fewer than DenseLimit rows.
    private const string DenseSql = """
        SELECT c.id
        FROM chunk c JOIN chapter ch ON ch.id = c.chapter_id
        WHERE (NOT @filter OR ch.book_id = ANY(@bookIds))
        ORDER BY c.embedding <=> @q
        LIMIT @denseLimit
        """;

    // websearch syntax ANDs every term, which returns nothing for most natural-language questions. Chunks matching every
    // term come first; the rest of the list is filled by partial matches, ranked by cover density of the OR form of the
    // same query. A partial match must still contain at least two of the terms when there are three or more: the plain
    // OR form matches a quarter of a large shelf on a word like "model" and turns the GIN lookup into a sequential scan.
    // The rewrites are only built for plain word queries: a textual rewrite would turn "a -b" into "a OR not b".
    // The text is what LexicalQuery.Prepare left of the query: at most forty words, no minus that is not an exclusion.
    // The query is parsed once for every text-search configuration the shelf uses, and each chunk is matched against
    // the query of its own language: a query stemmed as English ("procesy" becomes "procesi") finds nothing in chunks
    // stored unstemmed or stemmed as German.
    private const string LexicalSql = """
        WITH parsed AS (
          SELECT cfg::regconfig AS cfg, websearch_to_tsquery(cfg::regconfig, @text) AS all_terms
          FROM unnest(@configs) AS cfg
        ),
        terms AS (
          SELECT DISTINCT p.cfg, t FROM parsed p, unnest(string_to_array(p.all_terms::text, ' & ')) AS t WHERE t <> ''
        ),
        q AS (
          SELECT p.cfg, p.all_terms,
                 CASE WHEN @fallback THEN replace(p.all_terms::text, '&', '|')::tsquery ELSE p.all_terms END AS rank_terms,
                 CASE WHEN NOT @fallback THEN p.all_terms
                      WHEN (SELECT count(*) FROM terms t WHERE t.cfg = p.cfg) >= 3 THEN
                        (SELECT string_agg('(' || a.t || ' & ' || b.t || ')', ' | ') FROM terms a JOIN terms b ON b.cfg = a.cfg AND a.t < b.t WHERE a.cfg = p.cfg)::tsquery
                      ELSE replace(p.all_terms::text, '&', '|')::tsquery END AS match_terms
          FROM parsed p
        )
        SELECT c.id
        FROM chunk c JOIN chapter ch ON ch.id = c.chapter_id JOIN q ON q.cfg = c.lang
        WHERE c.tsv @@ q.match_terms AND (NOT @filter OR ch.book_id = ANY(@bookIds))
        ORDER BY (c.tsv @@ q.all_terms) DESC, ts_rank_cd(c.tsv, q.rank_terms) DESC, c.id
        LIMIT @lexicalLimit
        """;

    public async Task<CandidateLists> FindCandidatesAsync(
        ReadOnlyMemory<float> queryEmbedding,
        string queryText,
        IReadOnlyList<int>? bookIds,
        SearchMode mode,
        CancellationToken cancellationToken)
    {
        var search = options.Value;
        var dense = mode != SearchMode.Lexical;
        var lexicalText = mode == SearchMode.Dense ? null : LexicalQuery.Prepare(queryText);
        var lexical = lexicalText is not null;
        if (dense && queryEmbedding.IsEmpty)
        {
            throw new ArgumentException("A query embedding is required for dense and hybrid search", nameof(queryEmbedding));
        }

        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);

        // SET cannot take parameters; both values come from validated options. The languages ride along in the same
        // round trip: the book table is small and names every language the chunks were stored under.
        var languages = await connection.QueryAsync<string?>(new CommandDefinition(
            FormattableString.Invariant($"SET LOCAL hnsw.ef_search = {search.HnswEfSearch}; SET LOCAL hnsw.iterative_scan = relaxed_order; SELECT DISTINCT language FROM book"),
            transaction: transaction,
            cancellationToken: cancellationToken)).ConfigureAwait(false);

        var parameters = new
        {
            q = dense ? HalfVectors.FromFloats(queryEmbedding) : null,
            text = lexicalText,
            configs = languages.Select(TextSearchConfig.For).Append(TextSearchConfig.Default).Distinct(StringComparer.Ordinal).ToArray(),
            fallback = lexicalText is not null && !LexicalQuery.UsesOperators(lexicalText),
            filter = bookIds is { Count: > 0 },
            bookIds = bookIds?.ToArray() ?? [],
            denseLimit = search.DenseLimit,
            lexicalLimit = search.LexicalLimit,
        };

        // A query without a word (operators only, single letters) has a meaning to look for and no text.
        if (!dense && !lexical)
        {
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            return new CandidateLists([], []);
        }

        var sql = (dense, lexical) switch
        {
            (true, true) => DenseSql + ";\n" + LexicalSql,
            (true, false) => DenseSql,
            _ => LexicalSql,
        };

        List<string> denseIds = [];
        List<string> lexicalIds = [];
        using (var grid = await connection.QueryMultipleAsync(new CommandDefinition(sql, parameters, transaction, cancellationToken: cancellationToken)).ConfigureAwait(false))
        {
            if (dense)
            {
                denseIds = (await grid.ReadAsync<string>().ConfigureAwait(false)).ToList();
            }

            if (lexical)
            {
                lexicalIds = (await grid.ReadAsync<string>().ConfigureAwait(false)).ToList();
            }
        }

        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        return new CandidateLists(denseIds, lexicalIds);
    }

    public async Task<IReadOnlyList<ChunkRecord>> LoadChunksAsync(IReadOnlyList<string> chunkIds, CancellationToken cancellationToken)
    {
        if (chunkIds.Count == 0)
        {
            return [];
        }

        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        var rows = await connection.QueryAsync<ChunkRow>(new CommandDefinition(
            """
            SELECT c.id AS Id, b.slug AS Book, b.title AS BookTitle, ch.ordinal AS Chapter, c.ordinal AS Ordinal,
                   c.heading_path AS HeadingPath, c.content AS Content, c.tokens AS Tokens,
                   ch.title AS ChapterTitle, ch.number AS ChapterNumber
            FROM chunk c JOIN chapter ch ON ch.id = c.chapter_id JOIN book b ON b.id = ch.book_id
            WHERE c.id = ANY(@ids)
            """,
            new { ids = chunkIds.ToArray() },
            cancellationToken: cancellationToken)).ConfigureAwait(false);

        // Return in the caller's order; ids that vanished between the two queries are simply absent.
        var byId = rows.ToDictionary(r => r.Id, StringComparer.Ordinal);
        var result = new List<ChunkRecord>(chunkIds.Count);
        foreach (var id in chunkIds)
        {
            if (byId.TryGetValue(id, out var r))
            {
                result.Add(new ChunkRecord(r.Id, r.Book, r.BookTitle, r.Chapter, r.Ordinal, r.HeadingPath, r.Content, r.Tokens, r.ChapterTitle, r.ChapterNumber));
            }
        }

        return result;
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
}
