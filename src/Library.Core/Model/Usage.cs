namespace Library.Core.Model;

/// <summary>One MCP request worth remembering: a tool call, or the initialize handshake that starts a session.</summary>
/// <param name="SessionKey">The transport's session id when it issues one, otherwise a hash of the client's address and user agent.</param>
/// <param name="ArgumentsJson">The call's arguments as a JSON object; for initialize, the client's name and version.</param>
/// <param name="ResultSize">Characters in the result, null for initialize.</param>
/// <param name="BooksMatchedJson">For search_library: a JSON array of <c>{slug, bestScore}</c> in rank order.</param>
public sealed record ToolCall(
    DateTimeOffset At,
    string SessionKey,
    string? ClientName,
    string? ClientVersion,
    string Tool,
    string ArgumentsJson,
    int? ResultSize,
    string? BooksMatchedJson,
    int LatencyMs,
    bool IsError)
{
    public const string Initialize = "initialize";
}

public sealed record UsageReport(
    DateTimeOffset Since,
    int Calls,
    IReadOnlyList<ToolCallsPerDay> PerDay,
    IReadOnlyList<TopQuery> TopQueries,
    int Searches,
    int SearchesFollowedByRead,
    int Sessions,
    int SessionsWithoutCalls);

public sealed record ToolCallsPerDay(DateOnly Day, string Tool, int Calls);

public sealed record TopQuery(string Query, int Calls, DateTimeOffset LastAt);
