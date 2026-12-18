using Library.Core.Abstractions;
using Library.Core.Model;

namespace Library.Web.Hosting;

/// <param name="At">Milliseconds since 1970, by the worker's clock.</param>
/// <param name="Stage">What the running job was busy with; null between jobs.</param>
internal sealed record LoadSample(long At, int? CpuPercent, int? MemoryTotalMb, int? MemoryUsedMb, IReadOnlyList<Gpu> Gpus, string? Stage);

/// <param name="Now">This host's clock, which the chart follows instead of the browser's.</param>
internal sealed record LoadView(long Now, IReadOnlyList<LoadSample> Samples);

/// <summary>Collects the worker's readings of the last minutes in memory, so that the chart has a past when somebody opens it.</summary>
internal sealed partial class LoadHistory(IServiceProvider services, TimeProvider clock, ILogger<LoadHistory> logger) : BackgroundService
{
    public static readonly TimeSpan Kept = TimeSpan.FromMinutes(5);

    /// <summary>Twice as often as the worker reports, so that no reading is missed.</summary>
    private static readonly TimeSpan Interval = TimeSpan.FromSeconds(1);

    private static readonly TimeSpan AfterFailure = TimeSpan.FromSeconds(5);

    private readonly Lock gate = new();
    private readonly Queue<LoadSample> samples = new();

    /// <param name="after">Only samples newer than this.</param>
    public LoadView Read(long after)
    {
        lock (gate)
        {
            return new LoadView(clock.GetUtcNow().ToUnixTimeMilliseconds(), samples.Where(s => s.At > after).ToList());
        }
    }

    public void Add(HardwareReport report, IngestJob? running)
    {
        var sample = new LoadSample(report.At.ToUnixTimeMilliseconds(), report.CpuPercent, report.MemoryTotalMb, report.MemoryUsedMb, report.Gpus, Stage(running));
        lock (gate)
        {
            if (samples.Count > 0 && samples.Last().At >= sample.At)
            {
                return;
            }

            samples.Enqueue(sample);
            while (samples.Peek().At < sample.At - Kept.TotalMilliseconds)
            {
                samples.Dequeue();
            }
        }
    }

    /// <summary>The stages of a batch overlap, so the earliest one that is still going on names it.</summary>
    internal static string? Stage(IngestJob? running)
    {
        if (running is null)
        {
            return null;
        }

        bool Any(IngestBookState state) => running.Progress?.Books.Any(b => b.State == state) == true;
        return running.Kind == IngestJobKind.Remove ? "Removing"
            : Any(IngestBookState.Converting) ? "Reading"
            : Any(IngestBookState.Indexing) ? "Indexing"
            : Any(IngestBookState.Summarising) ? "Summaries"
            : "Working";
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            var pause = Interval;
            try
            {
                // Before the first migration every query would leave an error in the log of Postgres.
                await services.GetRequiredService<SchemaGate>().EnsureReadyAsync(stoppingToken);
                var jobs = services.GetRequiredService<IIngestJobs>();
                if ((await jobs.GetWorkerAsync(stoppingToken))?.Hardware is { } report)
                {
                    Add(report, await jobs.GetRunningAsync(stoppingToken));
                }
            }
            catch (Exception ex) when (!stoppingToken.IsCancellationRequested)
            {
                // The Status page says what is down; the chart only has a gap.
                Log.Failed(logger, ex);
                pause = AfterFailure;
            }
            catch (OperationCanceledException)
            {
                return;
            }

            await Task.Delay(pause, clock, stoppingToken).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        }
    }

    private static partial class Log
    {
        [LoggerMessage(Level = LogLevel.Debug, Message = "No reading of the machine's load")]
        public static partial void Failed(ILogger logger, Exception exception);
    }
}

internal static class LoadEndpoint
{
    /// <summary>Under <c>/api</c>, where a visitor without a session gets a 401 instead of the sign-in page.</summary>
    public const string Path = "/api/load";

    public static void MapLoad(this IEndpointRouteBuilder endpoints) => endpoints.MapGet(Path, (HttpContext context, LoadHistory history, long after = 0) =>
    {
        context.Response.Headers.CacheControl = "no-store";
        return TypedResults.Json(history.Read(after));
    });
}
