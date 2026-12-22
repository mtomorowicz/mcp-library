using Library.Core.Abstractions;
using Library.Core.Model;
using Library.Infrastructure;

namespace Library.Web.Components;

/// <summary>What a person can still do about a finished job.</summary>
internal static class JobSteps
{
    /// <summary>The payload that repeats what did not work; null when there is nothing to repeat.</summary>
    public static IngestJobPayload? Retry(IngestJob job)
    {
        if (job.Report is not { } report)
        {
            return null;
        }

        if (report.Error is not null && report.Books.Count == 0)
        {
            return job.Payload;
        }

        var files = report.Books.Where(b => b.Outcome == IngestOutcome.Failed || b.SummariesIncomplete).Select(b => b.File).OfType<string>().ToList();
        return files.Count == 0 ? null : job.Payload with { Files = files };
    }

    /// <summary>As <see cref="Retry(IngestJob)"/>, and null as well when a newer job already repeats it.</summary>
    /// <param name="jobs">Every job newer than this one, and any others.</param>
    public static IngestJobPayload? Retry(IngestJob job, IReadOnlyCollection<IngestJob> jobs)
    {
        if (Retry(job) is not { } payload)
        {
            return null;
        }

        // A removal names a book, not files. Left on the page after the book was removed by a later job, the button
        // would remove whatever was added under that name since.
        var repeated = job.Kind == IngestJobKind.Remove
            ? jobs.Any(j => j.Id > job.Id && j.Kind == IngestJobKind.Remove && string.Equals(j.Payload.Slug, job.Payload.Slug, StringComparison.Ordinal))
            : (payload.Files ?? []).Any(f => TakenUpAgain(job, f, jobs));
        return repeated ? null : payload;
    }

    /// <summary>Queues a job; a sentence about the service that is down when it could not be queued, else null.</summary>
    public static async Task<string?> QueueAsync(IIngestJobs jobs, IngestJobKind kind, IngestJobPayload payload, CancellationToken cancellationToken)
    {
        try
        {
            await jobs.EnqueueAsync(kind, payload, cancellationToken);
            return null;
        }
        catch (Exception ex) when (ServiceOutage.Identify(ex, cancellationToken) is { } service)
        {
            return $"Not queued: {service} does not answer. Try again in a moment.";
        }
    }

    /// <summary>True when a newer job took the file up again; the old report then needs no buttons.</summary>
    /// <param name="jobs">Every job newer than this one, and any others.</param>
    public static bool TakenUpAgain(IngestJob job, string? file, IEnumerable<IngestJob> jobs) =>
        jobs.Any(j => j.Id > job.Id && j.Kind == IngestJobKind.Add && j.Payload.Files?.Contains(file, StringComparer.Ordinal) == true);
}
