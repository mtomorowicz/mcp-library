using Dapper;
using Library.Core.Abstractions;
using Library.Core.Model;
using Npgsql;

namespace Library.Infrastructure.Postgres;

internal sealed class PostgresUsageLog(NpgsqlDataSource dataSource) : IUsageLog
{
    private const int TopQueries = 20;

    public async Task RecordAsync(ToolCall toolCall, CancellationToken cancellationToken)
    {
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await connection.ExecuteAsync(new CommandDefinition(
            """
            INSERT INTO tool_call (at, session_key, client_name, client_version, tool, arguments, result_size, books_matched, latency_ms, error, protocol_version)
            VALUES (@At, @SessionKey, @ClientName, @ClientVersion, @Tool, @ArgumentsJson::jsonb, @ResultSize, @BooksMatchedJson::jsonb, @LatencyMs, @IsError, @ProtocolVersion)
            """,
            // Npgsql writes timestamptz only from a UTC DateTimeOffset.
            toolCall with { At = toolCall.At.ToUniversalTime() },
            cancellationToken: cancellationToken)).ConfigureAwait(false);
    }

    public async Task<UsageReport> ReportAsync(DateTimeOffset since, TimeSpan followUpWindow, bool includeUi, CancellationToken cancellationToken)
    {
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        var parameters = new { since = since.ToUniversalTime(), window = followUpWindow, top = TopQueries, includeUi, ui = ToolCall.WebUi };

        var perDay = (await connection.QueryAsync<PerDayRow>(new CommandDefinition(
            """
            SELECT (at AT TIME ZONE 'UTC')::date AS Day, tool AS Tool, count(*)::int AS Calls
            FROM tool_call WHERE at >= @since AND (@includeUi OR client_name IS DISTINCT FROM @ui)
            GROUP BY 1, 2 ORDER BY 1, 2
            """, parameters, cancellationToken: cancellationToken)).ConfigureAwait(false)).ToList();

        var topQueries = (await connection.QueryAsync<TopQueryRow>(new CommandDefinition(
            """
            SELECT lower(trim(arguments->>'query')) AS Query, count(*)::int AS Calls, max(at) AS LastAt
            FROM tool_call WHERE at >= @since AND tool = 'search_library' AND arguments->>'query' IS NOT NULL
              AND (@includeUi OR client_name IS DISTINCT FROM @ui)
            GROUP BY 1 ORDER BY 2 DESC, 3 DESC LIMIT @top
            """, parameters, cancellationToken: cancellationToken)).ConfigureAwait(false)).ToList();

        var searches = await connection.QuerySingleAsync<(int Searches, int Followed)>(new CommandDefinition(
            """
            SELECT count(*)::int,
                   count(*) FILTER (WHERE EXISTS (
                       SELECT 1 FROM tool_call r
                       WHERE r.tool = 'read_section' AND r.session_key = s.session_key AND r.at > s.at AND r.at <= s.at + @window))::int
            FROM tool_call s WHERE s.at >= @since AND s.tool = 'search_library'
              AND (@includeUi OR s.client_name IS DISTINCT FROM @ui)
            """, parameters, cancellationToken: cancellationToken)).ConfigureAwait(false);

        // A session runs from one initialize of a key to the next; a session with no tool call in between never used the library.
        var sessions = await connection.QuerySingleAsync<(int Sessions, int Silent)>(new CommandDefinition(
            """
            WITH starts AS (
                SELECT session_key, at, lead(at) OVER (PARTITION BY session_key ORDER BY at) AS next_at
                FROM tool_call WHERE at >= @since AND tool = 'initialize')
            SELECT count(*)::int,
                   count(*) FILTER (WHERE NOT EXISTS (
                       SELECT 1 FROM tool_call c
                       WHERE c.session_key = starts.session_key AND c.tool <> 'initialize'
                         AND c.at >= starts.at AND (starts.next_at IS NULL OR c.at < starts.next_at)))::int
            FROM starts
            """, parameters, cancellationToken: cancellationToken)).ConfigureAwait(false);

        var perProtocol = (await connection.QueryAsync<(string ProtocolVersion, int Calls)>(new CommandDefinition(
            """
            SELECT coalesce(protocol_version, 'unknown'), count(*)::int
            FROM tool_call WHERE at >= @since AND tool <> 'initialize'
              AND (@includeUi OR client_name IS DISTINCT FROM @ui)
            GROUP BY 1 ORDER BY 2 DESC, 1
            """, parameters, cancellationToken: cancellationToken)).ConfigureAwait(false)).ToList();

        var fromUi = await connection.QuerySingleAsync<(int Searches, int Reads)>(new CommandDefinition(
            """
            SELECT count(*) FILTER (WHERE tool = 'search_library')::int, count(*) FILTER (WHERE tool = 'read_section')::int
            FROM tool_call WHERE at >= @since AND client_name = @ui
            """, parameters, cancellationToken: cancellationToken)).ConfigureAwait(false);

        return new UsageReport(
            since,
            perDay.Where(r => r.Tool != ToolCall.Initialize).Sum(r => r.Calls),
            perDay.Select(r => new ToolCallsPerDay(DateOnly.FromDateTime(r.Day), r.Tool, r.Calls)).ToList(),
            topQueries.Select(r => new TopQuery(r.Query, r.Calls, r.LastAt)).ToList(),
            searches.Searches,
            searches.Followed,
            sessions.Sessions,
            sessions.Silent,
            perProtocol.Select(r => new CallsPerProtocol(r.ProtocolVersion, r.Calls)).ToList(),
            new UiUsage(fromUi.Searches, fromUi.Reads));
    }

    public async Task<IReadOnlyList<UsageCandidate>> CandidatesAsync(DateTimeOffset since, TimeSpan followUpWindow, bool includeUi, CancellationToken cancellationToken)
    {
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        var parameters = new { since = since.ToUniversalTime(), includeUi, ui = ToolCall.WebUi };

        // Two small result sets joined in memory: the searches with their matched books, and every read since the date.
        var searches = (await connection.QueryAsync<SearchRow>(new CommandDefinition(
            """
            SELECT at AS At, session_key AS SessionKey, trim(arguments->>'query') AS Query, books_matched::text AS BooksMatchedJson
            FROM tool_call WHERE at >= @since AND tool = 'search_library' AND nullif(trim(arguments->>'query'), '') IS NOT NULL
              AND (@includeUi OR client_name IS DISTINCT FROM @ui)
            ORDER BY at
            """, parameters, cancellationToken: cancellationToken)).ConfigureAwait(false)).ToList();
        var reads = (await connection.QueryAsync<ReadRow>(new CommandDefinition(
            """
            SELECT at AS At, session_key AS SessionKey, arguments->>'book' AS Book, (arguments->>'chapter')::int AS Chapter
            FROM tool_call WHERE at >= @since AND tool = 'read_section' AND arguments->>'book' IS NOT NULL AND arguments->>'chapter' ~ '^[0-9]+$'
            ORDER BY at
            """, parameters, cancellationToken: cancellationToken)).ConfigureAwait(false)).ToList();

        var candidates = new List<UsageCandidate>();
        foreach (var group in searches.GroupBy(s => s.Query.ToLowerInvariant()).OrderByDescending(g => g.Count()).ThenByDescending(g => g.Max(s => s.At)))
        {
            var followed = group
                .SelectMany(s => reads.Where(r => r.SessionKey == s.SessionKey && r.At > s.At && r.At <= s.At + followUpWindow))
                .GroupBy(r => (r.Book, r.Chapter))
                .Select(g => new CandidateRead(g.Key.Book, g.Key.Chapter, g.Count()))
                .OrderByDescending(r => r.Count)
                .ThenBy(r => r.Book, StringComparer.Ordinal)
                .ThenBy(r => r.Chapter)
                .ToList();
            var latest = group.MaxBy(s => s.At)!;
            candidates.Add(new UsageCandidate(latest.Query, group.Count(), latest.At, followed, ParseBooks(latest.BooksMatchedJson)));
        }

        return candidates;
    }

    private static List<CandidateBook> ParseBooks(string? json)
    {
        if (string.IsNullOrEmpty(json))
        {
            return [];
        }

        try
        {
            using var document = System.Text.Json.JsonDocument.Parse(json);
            if (document.RootElement.ValueKind != System.Text.Json.JsonValueKind.Array)
            {
                return [];
            }

            return document.RootElement.EnumerateArray()
                .Where(b => b.TryGetProperty("slug", out var slug) && slug.ValueKind == System.Text.Json.JsonValueKind.String)
                .Select(b => new CandidateBook(
                    b.GetProperty("slug").GetString()!,
                    b.TryGetProperty("bestScore", out var score) && score.ValueKind == System.Text.Json.JsonValueKind.Number ? score.GetDouble() : null))
                .ToList();
        }
        catch (System.Text.Json.JsonException)
        {
            return [];
        }
    }

    private sealed class PerDayRow
    {
        public DateTime Day { get; set; }

        public string Tool { get; set; } = "";

        public int Calls { get; set; }
    }

    private sealed class SearchRow
    {
        public DateTimeOffset At { get; set; }

        public string SessionKey { get; set; } = "";

        public string Query { get; set; } = "";

        public string? BooksMatchedJson { get; set; }
    }

    private sealed class ReadRow
    {
        public DateTimeOffset At { get; set; }

        public string SessionKey { get; set; } = "";

        public string Book { get; set; } = "";

        public int Chapter { get; set; }
    }

    private sealed class TopQueryRow
    {
        public string Query { get; set; } = "";

        public int Calls { get; set; }

        public DateTimeOffset LastAt { get; set; }
    }
}
