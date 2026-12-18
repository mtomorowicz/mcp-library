using Dapper;
using Npgsql;

namespace Library.Infrastructure.Postgres;

/// <summary>Advisory lock numbers. All of them share the first number, so they cannot meet another application's.</summary>
internal static class AdvisoryLocks
{
    public const int Application = 0x6D6C6962; // "mlib"
    public const int Migrations = 1;
    public const int Pipeline = 2;
}

/// <summary>
/// Lets one process at a time write to the shelf. Postgres holds the lock for as long as the connection lives, so a killed
/// process frees it by itself.
/// </summary>
public sealed class PipelineLock(NpgsqlDataSource dataSource)
{
    /// <summary>Null when another process holds the lock.</summary>
    public async Task<PipelineLease?> TryAcquireAsync(CancellationToken cancellationToken)
    {
        var connection = await dataSource.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var acquired = await connection.ExecuteScalarAsync<bool>(new CommandDefinition(
                "SELECT pg_try_advisory_lock(@Application, @Pipeline)",
                new { AdvisoryLocks.Application, AdvisoryLocks.Pipeline },
                cancellationToken: cancellationToken)).ConfigureAwait(false);
            if (acquired)
            {
                return new PipelineLease(connection);
            }
        }
        catch
        {
            await connection.DisposeAsync().ConfigureAwait(false);
            throw;
        }

        await connection.DisposeAsync().ConfigureAwait(false);
        return null;
    }
}

public sealed class PipelineLease(NpgsqlConnection connection) : IAsyncDisposable
{
    /// <summary>Throws when the connection is gone, and the lock with it.</summary>
    public Task VerifyAsync(CancellationToken cancellationToken) =>
        connection.ExecuteScalarAsync<int>(new CommandDefinition("SELECT 1", cancellationToken: cancellationToken));

    public async ValueTask DisposeAsync()
    {
        try
        {
            // The pool resets a connection only when it hands it out again; until then the lock would stay.
            await connection.ExecuteAsync("SELECT pg_advisory_unlock(@Application, @Pipeline)", new { AdvisoryLocks.Application, AdvisoryLocks.Pipeline }).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is NpgsqlException or InvalidOperationException)
        {
            // A broken connection has already released it.
        }

        await connection.DisposeAsync().ConfigureAwait(false);
    }
}
