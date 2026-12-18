using Library.Core.Model;

namespace Library.Core.Abstractions;

public interface IIngestJobs
{
    Task<long> EnqueueAsync(IngestJobKind kind, IngestJobPayload payload, CancellationToken cancellationToken);

    /// <summary>Takes the oldest queued job and marks it running; null when none waits. Two callers never get the same job.</summary>
    Task<IngestJob?> ClaimAsync(CancellationToken cancellationToken);

    /// <summary>Says that the job is still being worked on and how far it is.</summary>
    Task BeatAsync(long id, IngestProgress? progress, CancellationToken cancellationToken);

    /// <summary>Closes a running job; a job that was given up as stale in the meantime stays as it is.</summary>
    Task FinishAsync(long id, IngestReport report, CancellationToken cancellationToken);

    /// <summary>Puts a running job back in the queue, for a worker that is told to stop.</summary>
    Task ReleaseAsync(long id, CancellationToken cancellationToken);

    /// <summary>Fails every running job without a heartbeat for this long and returns their ids.</summary>
    Task<IReadOnlyList<long>> FailStaleAsync(TimeSpan olderThan, CancellationToken cancellationToken);

    Task<IngestJob?> GetAsync(long id, CancellationToken cancellationToken);

    Task<IngestJob?> GetRunningAsync(CancellationToken cancellationToken);

    /// <summary>Newest first.</summary>
    Task<IReadOnlyList<IngestJob>> ListAsync(int limit, CancellationToken cancellationToken);

    Task<int> CountQueuedAsync(CancellationToken cancellationToken);

    /// <summary>Says that the worker itself is alive, busy or not.</summary>
    /// <param name="starting">True for the first beat of a process.</param>
    Task BeatWorkerAsync(string version, bool starting, HardwareReport hardware, CancellationToken cancellationToken);

    /// <summary>Null when no worker has ever run against this database.</summary>
    Task<IngestWorkerStatus?> GetWorkerAsync(CancellationToken cancellationToken);
}
