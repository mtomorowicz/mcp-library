using System.Text.Json;
using System.Text.Json.Serialization;
using Dapper;
using Library.Core.Abstractions;
using Library.Core.Model;
using Npgsql;

namespace Library.Infrastructure.Postgres;

internal sealed class PostgresIngestJobs(NpgsqlDataSource dataSource) : IIngestJobs
{
    private const string Columns = """
        id AS Id, kind AS Kind, status AS Status, payload::text AS Payload, created_at AS CreatedAt, started_at AS StartedAt,
        finished_at AS FinishedAt, heartbeat_at AS HeartbeatAt, progress::text AS Progress, report::text AS Report
        """;

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
    };

    public async Task<long> EnqueueAsync(IngestJobKind kind, IngestJobPayload payload, CancellationToken cancellationToken)
    {
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        return await connection.ExecuteScalarAsync<long>(new CommandDefinition(
            "INSERT INTO ingest_job (kind, payload) VALUES (@kind, @payload::jsonb) RETURNING id",
            new { kind = Name(kind), payload = JsonSerializer.Serialize(payload, Json) },
            cancellationToken: cancellationToken)).ConfigureAwait(false);
    }

    public async Task<IngestJob?> ClaimAsync(CancellationToken cancellationToken)
    {
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        var row = await connection.QuerySingleOrDefaultAsync<JobRow>(new CommandDefinition(
            $"""
            UPDATE ingest_job SET status = 'running', started_at = now(), heartbeat_at = now(), progress = NULL
            WHERE id = (SELECT id FROM ingest_job WHERE status = 'queued' ORDER BY id LIMIT 1 FOR UPDATE SKIP LOCKED)
            RETURNING {Columns}
            """,
            cancellationToken: cancellationToken)).ConfigureAwait(false);
        return row?.ToJob();
    }

    public Task BeatAsync(long id, IngestProgress? progress, CancellationToken cancellationToken) => ExecuteAsync(
        "UPDATE ingest_job SET heartbeat_at = now(), progress = coalesce(@progress::jsonb, progress) WHERE id = @id AND status = 'running'",
        new { id, progress = progress is null ? null : JsonSerializer.Serialize(progress, Json) },
        cancellationToken);

    public Task FinishAsync(long id, IngestReport report, CancellationToken cancellationToken) => ExecuteAsync(
        "UPDATE ingest_job SET status = @status, finished_at = now(), report = @report::jsonb WHERE id = @id AND status = 'running'",
        new { id, status = Name(report.ToStatus()), report = JsonSerializer.Serialize(report, Json) },
        cancellationToken);

    public Task ReleaseAsync(long id, CancellationToken cancellationToken) => ExecuteAsync(
        "UPDATE ingest_job SET status = 'queued', started_at = NULL, heartbeat_at = NULL, progress = NULL WHERE id = @id AND status = 'running'",
        new { id },
        cancellationToken);

    public async Task<IReadOnlyList<long>> FailStaleAsync(TimeSpan olderThan, CancellationToken cancellationToken)
    {
        var report = JsonSerializer.Serialize(new IngestReport([], "The worker stopped in the middle of this job. Queue it again; finished work is not repeated."), Json);
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        return (await connection.QueryAsync<long>(new CommandDefinition(
            """
            UPDATE ingest_job SET status = 'failed', finished_at = now(), report = @report::jsonb
            WHERE status = 'running' AND coalesce(heartbeat_at, created_at) < now() - @olderThan
            RETURNING id
            """,
            new { report, olderThan },
            cancellationToken: cancellationToken)).ConfigureAwait(false)).ToList();
    }

    public Task<IngestJob?> GetAsync(long id, CancellationToken cancellationToken) =>
        FindAsync("WHERE id = @id", new { id }, cancellationToken);

    public Task<IngestJob?> GetRunningAsync(CancellationToken cancellationToken) =>
        FindAsync("WHERE status = 'running' ORDER BY id DESC LIMIT 1", null, cancellationToken);

    public async Task<IReadOnlyList<IngestJob>> ListAsync(int limit, CancellationToken cancellationToken)
    {
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        var rows = await connection.QueryAsync<JobRow>(new CommandDefinition(
            $"SELECT {Columns} FROM ingest_job ORDER BY id DESC LIMIT @limit", new { limit }, cancellationToken: cancellationToken)).ConfigureAwait(false);
        return rows.Select(r => r.ToJob()).ToList();
    }

    public async Task<int> CountQueuedAsync(CancellationToken cancellationToken)
    {
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        return await connection.ExecuteScalarAsync<int>(new CommandDefinition(
            "SELECT count(*)::int FROM ingest_job WHERE status = 'queued'", cancellationToken: cancellationToken)).ConfigureAwait(false);
    }

    public Task BeatWorkerAsync(string version, bool starting, HardwareReport hardware, CancellationToken cancellationToken) => ExecuteAsync(
        """
        INSERT INTO ingest_worker (version, started_at, heartbeat_at, hardware) VALUES (@version, now(), now(), @hardware::jsonb)
        ON CONFLICT (id) DO UPDATE SET version = EXCLUDED.version, heartbeat_at = now(), hardware = EXCLUDED.hardware,
          started_at = CASE WHEN @starting THEN now() ELSE ingest_worker.started_at END
        """,
        new { version, starting, hardware = JsonSerializer.Serialize(hardware, Json) },
        cancellationToken);

    public async Task<IngestWorkerStatus?> GetWorkerAsync(CancellationToken cancellationToken)
    {
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        var row = await connection.QuerySingleOrDefaultAsync<WorkerRow>(new CommandDefinition(
            "SELECT version AS Version, started_at AS StartedAt, heartbeat_at AS HeartbeatAt, hardware::text AS Hardware FROM ingest_worker", cancellationToken: cancellationToken)).ConfigureAwait(false);
        return row is null ? null : new IngestWorkerStatus(
            row.Version, Utc(row.StartedAt), Utc(row.HeartbeatAt), row.Hardware is null ? null : JsonSerializer.Deserialize<HardwareReport>(row.Hardware, Json));
    }

    private async Task<IngestJob?> FindAsync(string filter, object? parameters, CancellationToken cancellationToken)
    {
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        var row = await connection.QuerySingleOrDefaultAsync<JobRow>(new CommandDefinition(
            $"SELECT {Columns} FROM ingest_job {filter}", parameters, cancellationToken: cancellationToken)).ConfigureAwait(false);
        return row?.ToJob();
    }

    private async Task ExecuteAsync(string sql, object parameters, CancellationToken cancellationToken)
    {
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await connection.ExecuteAsync(new CommandDefinition(sql, parameters, cancellationToken: cancellationToken)).ConfigureAwait(false);
    }

    private static string Name<T>(T value) where T : struct, Enum => value.ToString().ToLowerInvariant();

    private static DateTimeOffset Utc(DateTime value) => new(DateTime.SpecifyKind(value, DateTimeKind.Utc));

    /// <summary>A row written by hand can hold any JSON; one that does not fit reads as empty and fails as a job, not as a query.</summary>
    private static T? Parse<T>(string? json) where T : class
    {
        try
        {
            return json is null ? null : JsonSerializer.Deserialize<T>(json, Json);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private sealed class JobRow
    {
        public long Id { get; set; }

        public string Kind { get; set; } = "";

        public string Status { get; set; } = "";

        public string Payload { get; set; } = "";

        public DateTime CreatedAt { get; set; }

        public DateTime? StartedAt { get; set; }

        public DateTime? FinishedAt { get; set; }

        public DateTime? HeartbeatAt { get; set; }

        public string? Progress { get; set; }

        public string? Report { get; set; }

        public IngestJob ToJob() => new(
            Id,
            Enum.Parse<IngestJobKind>(Kind, ignoreCase: true),
            Enum.Parse<IngestJobStatus>(Status, ignoreCase: true),
            Parse<IngestJobPayload>(Payload) ?? new IngestJobPayload(),
            Utc(CreatedAt),
            StartedAt is null ? null : Utc(StartedAt.Value),
            FinishedAt is null ? null : Utc(FinishedAt.Value),
            HeartbeatAt is null ? null : Utc(HeartbeatAt.Value),
            Parse<IngestProgress>(Progress),
            Parse<IngestReport>(Report));
    }

    private sealed class WorkerRow
    {
        public string Version { get; set; } = "";

        public DateTime StartedAt { get; set; }

        public DateTime HeartbeatAt { get; set; }

        public string? Hardware { get; set; }
    }
}
