namespace Library.Core.Model;

/// <summary>One MCP request worth remembering: a tool call, or the initialize handshake that starts a session.</summary>
/// <param name="SessionKey">The transport's session id when it issues one, otherwise a hash of the client's address and user agent.</param>
/// <param name="ArgumentsJson">The call's arguments as a JSON object; for initialize, the client's name and version.</param>
/// <param name="ResultSize">Characters in the result, null for initialize.</param>
/// <param name="BooksMatchedJson">For search_library: a JSON array of <c>{slug, bestScore}</c> in rank order.</param>
/// <param name="ProtocolVersion">The MCP revision the call was made under; null when the client said nothing.</param>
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
    bool IsError,
    string? ProtocolVersion = null)
{
    public const string Initialize = "initialize";

    /// <summary>Client name of the web UI's own searches and reads, which are a person's and not an agent's.</summary>
    public const string WebUi = "library-web";
}

public sealed record UsageReport(
    DateTimeOffset Since,
    int Calls,
    IReadOnlyList<ToolCallsPerDay> PerDay,
    IReadOnlyList<TopQuery> TopQueries,
    int Searches,
    int SearchesFollowedByRead,
    int Sessions,
    int SessionsWithoutCalls,
    IReadOnlyList<CallsPerProtocol> PerProtocol,
    UiUsage Ui);

/// <summary>What people did in the web UI in the same period, counted apart from the agents' calls.</summary>
public sealed record UiUsage(int Searches, int Reads);

/// <param name="ProtocolVersion">"unknown" when the client never said.</param>
public sealed record CallsPerProtocol(string ProtocolVersion, int Calls);

/// <summary>A logged search that is not in the evaluation set yet: the draft of a new query, with the read that followed it when there was one.</summary>
/// <param name="Reads">Book and chapter of every read_section that followed one of the calls within the window, most frequent first.</param>
/// <param name="BooksMatched">The books the latest call matched, best first, as logged.</param>
public sealed record UsageCandidate(string Query, int Calls, DateTimeOffset LastAt, IReadOnlyList<CandidateRead> Reads, IReadOnlyList<CandidateBook> BooksMatched);

public sealed record CandidateRead(string Book, int Chapter, int Count);

public sealed record CandidateBook(string Slug, double? BestScore);

public sealed record ToolCallsPerDay(DateOnly Day, string Tool, int Calls);

public sealed record TopQuery(string Query, int Calls, DateTimeOffset LastAt);
