using Library.Core.Abstractions;

namespace Library.Core.Model;

public enum IngestJobKind
{
    Add,
    Remove,
}

public enum IngestJobStatus
{
    Queued,
    Running,
    Succeeded,
    Partial,
    Failed,
}

public sealed record IngestJob(
    long Id,
    IngestJobKind Kind,
    IngestJobStatus Status,
    IngestJobPayload Payload,
    DateTimeOffset CreatedAt,
    DateTimeOffset? StartedAt,
    DateTimeOffset? FinishedAt,
    DateTimeOffset? HeartbeatAt,
    IngestProgress? Progress,
    IngestReport? Report);

/// <summary>What the job works on. A row may be written by hand, so nothing in here is trusted before it is checked.</summary>
public sealed record IngestJobPayload
{
    /// <summary>For an add: names of files that are already in <c>raw/</c>.</summary>
    public IReadOnlyList<string>? Files { get; init; }

    /// <summary>For an add of a single file: what a person filled in for it.</summary>
    public BookOverrides? Overrides { get; init; }

    /// <summary>For an add: convert even when the book looks like one on the shelf.</summary>
    public bool Force { get; init; }

    /// <summary>For a remove: the book.</summary>
    public string? Slug { get; init; }
}

public enum IngestBookState
{
    Waiting,
    Converting,
    Converted,
    Indexing,
    Indexed,
    Summarising,
    Finished,
}

public sealed record IngestProgress(IReadOnlyList<IngestBookProgress> Books);

/// <param name="Outcome">Set once the book is finished.</param>
public sealed record IngestBookProgress(string File, IngestBookState State, IngestOutcome? Outcome = null);

public enum IngestOutcome
{
    Added,
    Unchanged,
    Duplicate,
    NeedsMetadata,
    Failed,
    Removed,
}

/// <param name="File">Name in <c>raw/</c>; null when a removed book had no source file there.</param>
/// <param name="Slug">The book on the shelf: the one added, or the one a duplicate repeats.</param>
/// <param name="SummariesIncomplete">The book is searchable, but the summary model failed for part of it.</param>
/// <param name="Warnings">What the conversion dropped or guessed, for a book this job converted.</param>
public sealed record IngestBookReport(string? File, IngestOutcome Outcome, string? Slug = null, string? Detail = null, bool SummariesIncomplete = false, IReadOnlyList<string>? Warnings = null);

/// <param name="Error">Why the whole job stopped; null when it ran to its end, whatever happened to single books.</param>
public sealed record IngestReport(IReadOnlyList<IngestBookReport> Books, string? Error = null)
{
    /// <summary>Partial means that something is left for a person to do, while the rest of the job is done.</summary>
    public IngestJobStatus ToStatus()
    {
        if (Error is not null || (Books.Count > 0 && Books.All(b => b.Outcome == IngestOutcome.Failed)))
        {
            return IngestJobStatus.Failed;
        }

        return Books.Any(b => b.Outcome is IngestOutcome.Failed or IngestOutcome.NeedsMetadata || b.SummariesIncomplete)
            ? IngestJobStatus.Partial
            : IngestJobStatus.Succeeded;
    }
}

/// <param name="Hardware">Null when the worker has not reported any reading.</param>
public sealed record IngestWorkerStatus(string Version, DateTimeOffset StartedAt, DateTimeOffset HeartbeatAt, HardwareReport? Hardware);
