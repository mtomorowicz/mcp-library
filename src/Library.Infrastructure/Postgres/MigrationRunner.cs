using System.Globalization;
using DbUp;
using DbUp.Engine.Output;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Library.Infrastructure.Configuration;

namespace Library.Infrastructure.Postgres;

/// <summary>Applies the embedded SQL scripts once each; both hosts call it before serving.</summary>
public sealed partial class MigrationRunner(IOptions<LibraryOptions> options, ILogger<MigrationRunner> logger)
{
    public void Run()
    {
        var upgrader = DeployChanges.To
            .PostgresqlDatabase(options.Value.ConnectionString)
            .WithScriptsEmbeddedInAssembly(typeof(MigrationRunner).Assembly, name => name.EndsWith(".sql", StringComparison.Ordinal))
            .WithTransactionPerScript()
            .LogTo(new LoggerAdapter(logger))
            .Build();

        var result = upgrader.PerformUpgrade();
        if (!result.Successful)
        {
            throw new InvalidOperationException($"Migration {result.ErrorScript?.Name} failed", result.Error);
        }

        var applied = result.Scripts.Count();
        Log.SchemaCurrent(logger, applied);
    }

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
