using Library.Core.Model;

namespace Library.Core.Abstractions;

public interface IUsageLog
{
    Task RecordAsync(ToolCall toolCall, CancellationToken cancellationToken);

    /// <param name="followUpWindow">How soon after a search a read_section in the same session counts as following it.</param>
    /// <param name="includeUi">Counts the web UI's calls with the agents'; they are only reported on their own otherwise.</param>
    Task<UsageReport> ReportAsync(DateTimeOffset since, TimeSpan followUpWindow, bool includeUi, CancellationToken cancellationToken);

    /// <summary>Every distinct search_library query since the date, with the reads that followed it, for drafting evaluation queries.</summary>
    Task<IReadOnlyList<UsageCandidate>> CandidatesAsync(DateTimeOffset since, TimeSpan followUpWindow, bool includeUi, CancellationToken cancellationToken);
}
