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
            INSERT INTO tool_call (at, session_key, client_name, client_version, tool, arguments, result_size, books_matched, latency_ms, error)
            VALUES (@At, @SessionKey, @ClientName, @ClientVersion, @Tool, @ArgumentsJson::jsonb, @ResultSize, @BooksMatchedJson::jsonb, @LatencyMs, @IsError)
            """,
            // Npgsql writes timestamptz only from a UTC DateTimeOffset.
            toolCall with { At = toolCall.At.ToUniversalTime() },
            cancellationToken: cancellationToken)).ConfigureAwait(false);
    }

    public async Task<UsageReport> ReportAsync(DateTimeOffset since, TimeSpan followUpWindow, CancellationToken cancellationToken)
    {
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        var parameters = new { since = since.ToUniversalTime(), window = followUpWindow, top = TopQueries };

        var perDay = (await connection.QueryAsync<PerDayRow>(new CommandDefinition(
            """
            SELECT (at AT TIME ZONE 'UTC')::date AS Day, tool AS Tool, count(*)::int AS Calls
            FROM tool_call WHERE at >= @since
            GROUP BY 1, 2 ORDER BY 1, 2
            """, parameters, cancellationToken: cancellationToken)).ConfigureAwait(false)).ToList();

        var topQueries = (await connection.QueryAsync<TopQueryRow>(new CommandDefinition(
            """
            SELECT lower(trim(arguments->>'query')) AS Query, count(*)::int AS Calls, max(at) AS LastAt
            FROM tool_call WHERE at >= @since AND tool = 'search_library' AND arguments->>'query' IS NOT NULL
            GROUP BY 1 ORDER BY 2 DESC, 3 DESC LIMIT @top
            """, parameters, cancellationToken: cancellationToken)).ConfigureAwait(false)).ToList();

        var searches = await connection.QuerySingleAsync<(int Searches, int Followed)>(new CommandDefinition(
            """
            SELECT count(*)::int,
                   count(*) FILTER (WHERE EXISTS (
                       SELECT 1 FROM tool_call r
                       WHERE r.tool = 'read_section' AND r.session_key = s.session_key AND r.at > s.at AND r.at <= s.at + @window))::int
            FROM tool_call s WHERE s.at >= @since AND s.tool = 'search_library'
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

        return new UsageReport(
            since,
            perDay.Where(r => r.Tool != ToolCall.Initialize).Sum(r => r.Calls),
            perDay.Select(r => new ToolCallsPerDay(DateOnly.FromDateTime(r.Day), r.Tool, r.Calls)).ToList(),
            topQueries.Select(r => new TopQuery(r.Query, r.Calls, r.LastAt)).ToList(),
            searches.Searches,
            searches.Followed,
            sessions.Sessions,
            sessions.Silent);
    }

    private sealed class PerDayRow
    {
        public DateTime Day { get; set; }

        public string Tool { get; set; } = "";

        public int Calls { get; set; }
    }

    private sealed class TopQueryRow
    {
        public string Query { get; set; } = "";

        public int Calls { get; set; }

        public DateTimeOffset LastAt { get; set; }
    }
}
