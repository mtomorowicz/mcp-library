using Library.Core.Abstractions;
using Library.Infrastructure.Telemetry;

namespace Library.Mcp.Hosting;

/// <summary>Feeds the chunks-per-book gauges: one cheap query every five minutes instead of one per scrape.</summary>
internal sealed partial class IndexStatisticsRefresher(ILibraryStore store, IndexStatistics statistics, ILogger<IndexStatisticsRefresher> logger) : BackgroundService
{
    public static readonly TimeSpan Interval = TimeSpan.FromMinutes(5);

    public async Task RefreshAsync(CancellationToken cancellationToken) =>
        statistics.Update(await store.GetIndexStatusAsync(cancellationToken));

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(Interval);
        do
        {
            try
            {
                await RefreshAsync(stoppingToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                Log.RefreshFailed(logger, ex);
            }
        }
        while (await timer.WaitForNextTickAsync(stoppingToken));
    }

    private static partial class Log
    {
        [LoggerMessage(Level = LogLevel.Warning, Message = "Index statistics refresh failed; gauges keep the previous values")]
        public static partial void RefreshFailed(ILogger logger, Exception exception);
    }
}
