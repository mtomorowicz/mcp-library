using Library.Core.Model;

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

    /// <summary>True when a newer job took the file up again; the old report then needs no buttons.</summary>
    /// <param name="jobs">Every job newer than this one, and any others.</param>
    public static bool TakenUpAgain(IngestJob job, string? file, IEnumerable<IngestJob> jobs) =>
        jobs.Any(j => j.Id > job.Id && j.Kind == IngestJobKind.Add && j.Payload.Files?.Contains(file, StringComparer.Ordinal) == true);
}
