using System.Globalization;
using Dapper;
using DbUp;
using DbUp.Engine;
using DbUp.Engine.Output;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Library.Infrastructure.Configuration;
using Npgsql;

namespace Library.Infrastructure.Postgres;

public enum SchemaState
{
    Current,
    DatabaseOlder,
    DatabaseNewer,
}

/// <param name="Expected">Last migration this binary carries.</param>
/// <param name="Database">Last migration the database has, null when it has none.</param>
public sealed record SchemaVersions(SchemaState State, string Expected, string? Database);

/// <summary>Applies the embedded SQL scripts once each; the MCP server calls it at start, the CLI before a command that writes.</summary>
public sealed partial class MigrationRunner(IOptions<LibraryOptions> options, ILogger<MigrationRunner> logger)
{
    public void Run()
    {
        // The MCP server and the worker start together, and DbUp itself does not keep two runs apart. Closing the connection frees the lock.
        using var connection = new NpgsqlConnection(new NpgsqlConnectionStringBuilder(options.Value.ConnectionString) { Pooling = false }.ConnectionString);
        connection.Open();
        connection.Execute("SELECT pg_advisory_lock(@Application, @Migrations)", new { AdvisoryLocks.Application, AdvisoryLocks.Migrations }, commandTimeout: 0);

        var result = Engine().PerformUpgrade();
        if (!result.Successful)
        {
            throw new InvalidOperationException(
                result.ErrorScript is null ? $"The schema could not be migrated: {result.Error.Message}" : $"Migration {result.ErrorScript.Name} failed", result.Error);
        }

        var applied = result.Scripts.Count();
        Log.SchemaCurrent(logger, applied);
    }

    /// <summary>Compares the database with this binary and changes nothing.</summary>
    public SchemaVersions Inspect()
    {
        var engine = Engine();
        var embedded = engine.GetDiscoveredScripts().Select(s => ShortName(s.Name)).Order(StringComparer.Ordinal).ToList();
        var applied = engine.GetExecutedScripts().Select(ShortName).Order(StringComparer.Ordinal).ToList();
        var state = embedded.Except(applied, StringComparer.Ordinal).Any() ? SchemaState.DatabaseOlder
            : applied.Except(embedded, StringComparer.Ordinal).Any() ? SchemaState.DatabaseNewer
            : SchemaState.Current;
        return new SchemaVersions(state, embedded[^1], applied.LastOrDefault());
    }

    private UpgradeEngine Engine() => DeployChanges.To
        .PostgresqlDatabase(options.Value.ConnectionString)
        .WithScriptsEmbeddedInAssembly(typeof(MigrationRunner).Assembly, name => name.EndsWith(".sql", StringComparison.Ordinal))
        .WithTransactionPerScript()
        .LogTo(new LoggerAdapter(logger))
        .Build();

    // Library.Infrastructure.Postgres.Migrations.001_schema.sql → 001_schema
    private static string ShortName(string script) => Path.GetFileNameWithoutExtension(script).Split('.')[^1];

    private static partial class Log
    {
        [LoggerMessage(Level = LogLevel.Information, Message = "Database schema is current; {Count} script(s) applied in this run")]
        public static partial void SchemaCurrent(ILogger logger, int count);
    }

    private sealed class LoggerAdapter(ILogger logger) : IUpgradeLog
    {
        // DbUp hands over composite-format strings; they are rendered first so the template stays constant.
        public void LogTrace(string format, params object[] args) => Write(LogLevel.Trace, null, format, args);

        public void LogDebug(string format, params object[] args) => Write(LogLevel.Debug, null, format, args);

        public void LogInformation(string format, params object[] args) => Write(LogLevel.Information, null, format, args);

        public void LogWarning(string format, params object[] args) => Write(LogLevel.Warning, null, format, args);

        public void LogError(string format, params object[] args) => Write(LogLevel.Error, null, format, args);

        public void LogError(Exception ex, string format, params object[] args) => Write(LogLevel.Error, ex, format, args);

        private void Write(LogLevel level, Exception? exception, string format, object[] args)
        {
            if (!logger.IsEnabled(level))
            {
                return;
            }

            var message = args.Length == 0 ? format : string.Format(CultureInfo.InvariantCulture, format, args);
            logger.Log(level, exception, "DbUp: {Message}", message);
        }
    }
}
