using Library.Core.Model;

namespace Library.Core.Abstractions;

public interface IUsageLog
{
    Task RecordAsync(ToolCall toolCall, CancellationToken cancellationToken);

    /// <param name="followUpWindow">How soon after a search a read_section in the same session counts as following it.</param>
    Task<UsageReport> ReportAsync(DateTimeOffset since, TimeSpan followUpWindow, CancellationToken cancellationToken);
}
