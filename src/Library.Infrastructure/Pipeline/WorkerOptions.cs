using System.ComponentModel.DataAnnotations;

namespace Library.Infrastructure.Pipeline;

public sealed record WorkerOptions
{
    public const string Section = "Worker";

    /// <summary>How often the worker looks for a job, and how often a running job reports progress.</summary>
    [Range(0.02, 60)]
    public double PollSeconds { get; init; } = 2;

    /// <summary>A running job without a sign of life for this long belongs to a worker that is gone.</summary>
    [Range(0.1, 3600)]
    public double StaleAfterSeconds { get; init; } = 120;
}
