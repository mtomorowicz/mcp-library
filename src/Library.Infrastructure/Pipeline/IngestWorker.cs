using Library.Core.Abstractions;
using Library.Core.Model;
using Library.Infrastructure.Configuration;
using Library.Infrastructure.Conversion;
using Library.Infrastructure.Conversion.Epub;
using Library.Infrastructure.Postgres;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Library.Infrastructure.Pipeline;

/// <summary>
/// Takes jobs from <c>ingest_job</c> one at a time and runs them under the pipeline lock. Told to stop, it puts its job back
/// in the queue; killed, it leaves a job that the next worker fails once the heartbeat is old enough.
/// </summary>
public sealed partial class IngestWorker(
    IIngestJobs jobs,
    PipelineLock pipelineLock,
    IngestPipeline pipeline,
    BookRemover remover,
    IOptions<LibraryOptions> library,
    IOptions<WorkerOptions> options,
    ILogger<IngestWorker> logger)
{
    private TimeSpan Poll => TimeSpan.FromSeconds(options.Value.PollSeconds);

    public async Task RunAsync(CancellationToken stop)
    {
        Log.Started(logger, ReleaseVersion.Current);
        var starting = true;
        while (!stop.IsCancellationRequested)
        {
            var worked = false;
            try
            {
                await jobs.BeatWorkerAsync(ReleaseVersion.Current, starting, stop).ConfigureAwait(false);
                starting = false;
                foreach (var id in await jobs.FailStaleAsync(TimeSpan.FromSeconds(options.Value.StaleAfterSeconds), stop).ConfigureAwait(false))
                {
                    Log.Stale(logger, id);
                }

                worked = await RunNextAsync(stop).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (stop.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                // The database went away, most likely; the loop is the retry.
                Log.LoopFailed(logger, ex);
            }

            if (!worked)
            {
                await Task.Delay(Poll, stop).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            }
        }

        Log.Stopped(logger);
    }

    /// <returns>False when there was nothing to do, or a command holds the pipeline.</returns>
    public async Task<bool> RunNextAsync(CancellationToken stop)
    {
        if (await jobs.CountQueuedAsync(stop).ConfigureAwait(false) == 0)
        {
            return false;
        }

        await using var lease = await pipelineLock.TryAcquireAsync(stop).ConfigureAwait(false);
        if (lease is null || await jobs.ClaimAsync(stop).ConfigureAwait(false) is not { } job)
        {
            return false;
        }

        Log.JobStarted(logger, job.Id, job.Kind);
        var report = await RunJobAsync(job, lease, stop).ConfigureAwait(false);
        if (report is null)
        {
            await jobs.ReleaseAsync(job.Id, CancellationToken.None).ConfigureAwait(false);
            Log.JobReleased(logger, job.Id);
            return false;
        }

        await jobs.FinishAsync(job.Id, report, CancellationToken.None).ConfigureAwait(false);
        var status = report.ToStatus();
        Log.JobFinished(logger, job.Id, status, report.Error);
        return true;
    }

    /// <returns>Null when the worker was told to stop before the job was done.</returns>
    private async Task<IngestReport?> RunJobAsync(IngestJob job, PipelineLease lease, CancellationToken stop)
    {
        using var work = CancellationTokenSource.CreateLinkedTokenSource(stop);
        using var finished = new CancellationTokenSource();
        var progress = new LatestProgress();
        var beating = BeatAsync(job.Id, lease, progress, work, finished.Token);
        try
        {
            return job.Kind == IngestJobKind.Add
                ? await AddAsync(job.Payload, progress, work.Token).ConfigureAwait(false)
                : await RemoveAsync(job.Payload, work.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested)
        {
            return null;
        }
        catch (OperationCanceledException) when (work.IsCancellationRequested)
        {
            return new IngestReport([], "The worker lost its database connection. Queue the job again; finished work is not repeated.");
        }
        catch (IngestStoppedException ex)
        {
            return ex.Report.Error is null ? ex.Report with { Error = $"Stopped at {ex.Stage}: {ex.Message}" } : ex.Report;
        }
        catch (Exception ex)
        {
            Log.JobFailed(logger, ex, job.Id);
            return new IngestReport([], ServiceOutage.Describe(ex, stop) ?? $"{ex.GetType().Name}: {ex.Message}");
        }
        finally
        {
            // The heartbeat uses the connection that holds the lock, so it must be over before the lock is released.
            await finished.CancelAsync().ConfigureAwait(false);
            await beating.ConfigureAwait(false);
        }
    }

    private async Task<IngestReport> AddAsync(IngestJobPayload payload, LatestProgress progress, CancellationToken cancellationToken)
    {
        var files = payload.Files ?? [];
        var problem = files.Count == 0 ? "The job names no files"
            : files.FirstOrDefault(f => !IsFileName(f)) is { } bad ? $"'{bad}' is not the name of a file in raw/"
            : payload.Overrides is not null && files.Count != 1 ? "A title, author or slug can be given for one file only"
            : await CheckSlugAsync(files, payload.Overrides?.Slug, cancellationToken).ConfigureAwait(false);
        if (problem is not null)
        {
            return new IngestReport([], problem);
        }

        await pipeline.ProbeAsync(cancellationToken).ConfigureAwait(false);
        return await pipeline.RunAsync(new IngestRequest(files, payload.Overrides, payload.Force), progress, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>The converter replaces the folder of a slug it is given, so one that belongs to another book is refused here.</summary>
    private async Task<string?> CheckSlugAsync(IReadOnlyList<string> files, string? slug, CancellationToken cancellationToken)
    {
        if (slug is null)
        {
            return null;
        }

        if (!Slugger.IsSlug(slug))
        {
            return $"'{slug}' is not a slug: use lower-case letters, digits and single dashes";
        }

        var source = Path.Combine(library.Value.DataRoot, "raw", files[0]);
        var holder = BookManifestFile.TryRead(Path.Combine(library.Value.DataRoot, "md", slug, BookManifestFile.FileName));
        return holder is null || (File.Exists(source) && holder.Book.SourceSha256 == await EpubConverter.HashAsync(source, cancellationToken).ConfigureAwait(false))
            ? null
            : $"The slug '{slug}' belongs to '{holder.Book.Title}'";
    }

    private async Task<IngestReport> RemoveAsync(IngestJobPayload payload, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(payload.Slug))
        {
            return new IngestReport([], "The job names no book");
        }

        var removal = await remover.RemoveAsync(payload.Slug, markdown: true, sources: true, cancellationToken).ConfigureAwait(false);
        if (!removal.Anything)
        {
            return new IngestReport([], $"'{payload.Slug}' is not on the shelf");
        }

        return new IngestReport(removal.Sources.Count == 0
            ? [new IngestBookReport(null, IngestOutcome.Removed, payload.Slug)]
            : removal.Sources.Select(s => new IngestBookReport(s, IngestOutcome.Removed, payload.Slug, $"Moved to raw/{BookRemover.RemovedFolder}/")).ToList());
    }

    private async Task BeatAsync(long id, PipelineLease lease, LatestProgress progress, CancellationTokenSource work, CancellationToken finished)
    {
        while (true)
        {
            await Task.Delay(Poll, finished).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            if (finished.IsCancellationRequested)
            {
                return;
            }

            try
            {
                await lease.VerifyAsync(CancellationToken.None).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                Log.LockLost(logger, ex, id);
                await work.CancelAsync().ConfigureAwait(false);
                return;
            }

            try
            {
                await jobs.BeatAsync(id, progress.Value, CancellationToken.None).ConfigureAwait(false);
                await jobs.BeatWorkerAsync(ReleaseVersion.Current, starting: false, CancellationToken.None).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                Log.BeatFailed(logger, ex, id);
            }
        }
    }

    private static bool IsFileName(string text) =>
        text.Length > 0 && text[0] != '.' && !text.AsSpan().ContainsAny('/', '\\') && !text.Contains('\0', StringComparison.Ordinal);

    private sealed class LatestProgress : IIngestObserver
    {
        private volatile IngestProgress? value;

        public IngestProgress? Value => value;

        public void Progressed(IngestProgress progress) => value = progress;
    }

    private static partial class Log
    {
        [LoggerMessage(Level = LogLevel.Information, Message = "Ingest worker {Version} is waiting for jobs")]
        public static partial void Started(ILogger logger, string version);

        [LoggerMessage(Level = LogLevel.Information, Message = "Ingest worker stopped")]
        public static partial void Stopped(ILogger logger);

        [LoggerMessage(Level = LogLevel.Information, Message = "Job {Id} ({Kind}) started")]
        public static partial void JobStarted(ILogger logger, long id, IngestJobKind kind);

        [LoggerMessage(Level = LogLevel.Information, Message = "Job {Id} ended {Status} {Error}")]
        public static partial void JobFinished(ILogger logger, long id, IngestJobStatus status, string? error);

        [LoggerMessage(Level = LogLevel.Information, Message = "Job {Id} is back in the queue: the worker is stopping")]
        public static partial void JobReleased(ILogger logger, long id);

        [LoggerMessage(Level = LogLevel.Error, Message = "Job {Id} failed")]
        public static partial void JobFailed(ILogger logger, Exception exception, long id);

        [LoggerMessage(Level = LogLevel.Warning, Message = "Job {Id} was left running by a worker that is gone; marked as failed")]
        public static partial void Stale(ILogger logger, long id);

        [LoggerMessage(Level = LogLevel.Error, Message = "Job {Id}: the connection that holds the pipeline lock is gone; stopping the job")]
        public static partial void LockLost(ILogger logger, Exception exception, long id);

        [LoggerMessage(Level = LogLevel.Warning, Message = "Job {Id}: progress could not be stored")]
        public static partial void BeatFailed(ILogger logger, Exception exception, long id);

        [LoggerMessage(Level = LogLevel.Warning, Message = "The worker could not look for jobs; trying again")]
        public static partial void LoopFailed(ILogger logger, Exception exception);
    }
}
