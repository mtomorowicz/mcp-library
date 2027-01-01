using Library.Core.Abstractions;
using Library.Core.Model;
using Library.Infrastructure;
using Library.Infrastructure.Indexing;
using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace Library.Web.Hosting;

internal sealed record DependencyStatus(string Name, bool Up, string? Reason);

internal sealed record ShelfCounts(int Books, int Indexed, int Chapters, int Chunks);

internal sealed record IndexFile(int Tokens, int Lines);

/// <param name="Worker">Null when none has ever started.</param>
internal sealed record IngestStatus(IngestWorkerStatus? Worker, bool WorkerUp, int Queued, IngestJob? Running);

/// <param name="Stale">The worker has stopped sending readings, so the figures may be wrong by now.</param>
internal sealed record GpuStatus(IReadOnlyList<Gpu> Gpus, TimeSpan Age, bool Stale);

/// <param name="Ingest">Null with <paramref name="Shelf"/> while the database cannot be read.</param>
internal sealed record StatusSnapshot(IReadOnlyList<DependencyStatus> Dependencies, IngestStatus? Ingest, ShelfCounts? Shelf, IndexFile? Index)
{
    public bool AllUp => Dependencies.All(d => d.Up) && Ingest?.WorkerUp == true;
}

internal sealed class StatusReader(HealthCheckService health, IIngestJobs jobs, ILibraryStore store, IndexGenerator index, ITokenCounter tokens, TimeProvider clock)
{
    /// <summary>The worker writes a heartbeat every two seconds, also in the middle of a job.</summary>
    private static readonly TimeSpan WorkerSilence = TimeSpan.FromSeconds(30);

    /// <summary>Null when the worker has not reported any reading.</summary>
    public GpuStatus? Gpus(IngestWorkerStatus? worker)
    {
        if (worker?.Hardware is not { } report)
        {
            return null;
        }

        var age = clock.GetUtcNow() - report.At;
        return new GpuStatus(report.Gpus, age, age > WorkerSilence);
    }

    // One object, replaced whole: two pages read it at the same time.
    private Counted? counted;

    public bool IsUp(IngestWorkerStatus? worker) => worker is not null && clock.GetUtcNow() - worker.HeartbeatAt < WorkerSilence;

    public async Task<StatusSnapshot> ReadAsync(CancellationToken cancellationToken)
    {
        var report = await health.CheckHealthAsync(cancellationToken);
        var dependencies = report.Entries
            .Select(e => new DependencyStatus(e.Key, e.Value.Status == HealthStatus.Healthy, e.Value.Status == HealthStatus.Healthy ? null : e.Value.Description ?? e.Value.Exception?.Message))
            .ToList();
        IngestStatus? ingest = null;
        ShelfCounts? shelf = null;
        if (report.Entries["schema"].Status == HealthStatus.Healthy)
        {
            try
            {
                var worker = await jobs.GetWorkerAsync(cancellationToken);
                ingest = new IngestStatus(
                    worker,
                    IsUp(worker),
                    await jobs.CountQueuedAsync(cancellationToken),
                    await jobs.GetRunningAsync(cancellationToken));
                var books = await store.GetIndexStatusAsync(cancellationToken);
                shelf = new ShelfCounts(books.Count, books.Count(b => b.IndexedAt is not null), books.Sum(b => b.Chapters), books.Sum(b => b.Chunks));
            }
            catch (Exception ex) when (ServiceOutage.Identify(ex, cancellationToken) is not null)
            {
                // Went away between the check and the query; the next refresh reports it.
            }
        }

        return new StatusSnapshot(dependencies, ingest, shelf, await ReadIndexAsync(cancellationToken));
    }

    private async Task<IndexFile?> ReadIndexAsync(CancellationToken cancellationToken)
    {
        var file = new FileInfo(index.IndexPath);
        if (!file.Exists)
        {
            return null;
        }

        var known = counted;
        if (known is not null && known.WrittenAt == file.LastWriteTimeUtc)
        {
            return known.File;
        }

        try
        {
            var text = await File.ReadAllTextAsync(file.FullName, cancellationToken);
            var result = new IndexFile(tokens.Count(text), text.Count(c => c == '\n'));
            counted = new Counted(file.LastWriteTimeUtc, result);
            return result;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // generate-index is replacing the file; the next refresh reads the new one.
            return known?.File;
        }
    }

    private sealed record Counted(DateTime WrittenAt, IndexFile File);
}
