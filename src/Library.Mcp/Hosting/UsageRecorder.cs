using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Library.Core.Abstractions;
using Library.Core.Model;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace Library.Mcp.Hosting;

/// <summary>
/// Writes one <c>tool_call</c> row per tool call and per initialize handshake. The transport runs stateless, so there is
/// no session id to record; the key is a hash of the client's address and user agent, and the initialize row marks where
/// a session starts. A failed write is logged and never fails the call.
/// </summary>
internal sealed partial class UsageRecorder(IUsageLog log, IHttpContextAccessor http, TimeProvider clock, ILogger<UsageRecorder> logger)
{
    private const string SessionHeader = "Mcp-Session-Id";
    private const string ProtocolHeader = "MCP-Protocol-Version";
    private const string ProtocolMetaKey = "io.modelcontextprotocol/protocolVersion";
    private const int MaxRememberedSessions = 4096;

    // The revision each session negotiated at initialize, for calls that carry neither _meta nor the header.
    private readonly ConcurrentDictionary<string, string> negotiated = new(StringComparer.Ordinal);

    public McpRequestHandler<CallToolRequestParams, CallToolResult> WrapCallTool(McpRequestHandler<CallToolRequestParams, CallToolResult> next) =>
        async (context, cancellationToken) =>
        {
            var at = clock.GetUtcNow();
            var started = clock.GetTimestamp();
            CallToolResult? result = null;
            var threw = false;
            try
            {
                result = await next(context, cancellationToken).ConfigureAwait(false);
                return result;
            }
            catch
            {
                threw = true;
                throw;
            }
            finally
            {
                var latency = (int)clock.GetElapsedTime(started).TotalMilliseconds;
                await RecordSafeAsync(Describe(context, result, threw, at, latency)).ConfigureAwait(false);
            }
        };

    /// <summary>The stateless transport answers initialize before any server-side pipeline runs, so the HTTP middleware reports it here.</summary>
    public Task RecordInitializeAsync(JsonElement? clientInfo, string? protocolVersion)
    {
        string? Field(string name) => clientInfo is { ValueKind: JsonValueKind.Object } info && info.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
        var session = SessionKey();
        if (protocolVersion is not null)
        {
            if (negotiated.Count >= MaxRememberedSessions)
            {
                negotiated.Clear();
            }

            negotiated[session] = protocolVersion;
        }

        return RecordSafeAsync(new ToolCall(
            clock.GetUtcNow(), session, Field("name"), Field("version"), ToolCall.Initialize,
            clientInfo is { ValueKind: JsonValueKind.Object } ? clientInfo.Value.GetRawText() : "{}", null, null, 0, false, protocolVersion));
    }

    // The log says what was asked, it does not keep it: a request may be megabytes, and every call is a row.
    private const int MaxRecordedText = 2000;

    private static string Recorded(IEnumerable<KeyValuePair<string, JsonElement>> arguments)
    {
        var text = JsonSerializer.Serialize(arguments.ToDictionary(a => a.Key, a => a.Value));
        if (text.Length <= MaxRecordedText * 4)
        {
            return text;
        }

        text = JsonSerializer.Serialize(arguments.ToDictionary(
            a => a.Key,
            a => a.Value.ValueKind == JsonValueKind.String && a.Value.GetString() is { Length: > MaxRecordedText } value
                ? JsonSerializer.SerializeToElement(string.Concat(value.AsSpan(0, char.IsHighSurrogate(value[MaxRecordedText - 1]) ? MaxRecordedText - 1 : MaxRecordedText), "\u2026"))
                : a.Value));
        return text.Length <= MaxRecordedText * 4 ? text : "{\"truncated\":true}";
    }

    private ToolCall Describe(RequestContext<CallToolRequestParams> context, CallToolResult? result, bool threw, DateTimeOffset at, int latencyMs)
    {
        var tool = context.Params?.Name ?? "?";
        var arguments = context.Params?.Arguments is { } args ? Recorded(args) : "{}";
        int? size = result is null ? null : result.StructuredContent?.GetRawText().Length ?? result.Content.OfType<TextContentBlock>().Sum(t => t.Text.Length);
        string? books = null;
        if (tool == "search_library" && result?.StructuredContent is { ValueKind: JsonValueKind.Object } structured
            && structured.TryGetProperty("booksMatched", out var matched) && matched.ValueKind == JsonValueKind.Array)
        {
            books = JsonSerializer.Serialize(matched.EnumerateArray().Select(b => new BookMatched(
                b.TryGetProperty("slug", out var slug) ? slug.GetString() : null,
                b.TryGetProperty("bestScore", out var score) && score.ValueKind == JsonValueKind.Number ? score.GetDouble() : null)));
        }

        var session = SessionKey();
        return new ToolCall(at, session, context.Server.ClientInfo?.Name, context.Server.ClientInfo?.Version, tool, arguments, size, books, latencyMs, threw || result?.IsError == true, ProtocolVersion(context, session));
    }

    /// <summary>2026-07-28 clients say it on every request in _meta; older ones in the header after initialize, or only at initialize.</summary>
    private string? ProtocolVersion(RequestContext<CallToolRequestParams> context, string session)
    {
        if (context.Params?.Meta?[ProtocolMetaKey] is { } meta && meta.GetValueKind() == JsonValueKind.String)
        {
            return meta.GetValue<string>();
        }

        if (http.HttpContext?.Request.Headers.TryGetValue(ProtocolHeader, out var header) == true && !string.IsNullOrEmpty(header))
        {
            return header.ToString();
        }

        return negotiated.TryGetValue(session, out var version) ? version : null;
    }

    private string SessionKey()
    {
        var context = http.HttpContext;
        if (context is null)
        {
            return "unknown";
        }

        if (context.Request.Headers.TryGetValue(SessionHeader, out var session) && !string.IsNullOrEmpty(session))
        {
            return "sid:" + Hash(session.ToString());
        }

        return "client:" + Hash(FormattableString.Invariant($"{context.Connection.RemoteIpAddress}|{context.Request.Headers.UserAgent}"));
    }

    private sealed record BookMatched(string? Slug, double? BestScore);

    private static string Hash(string text) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)))[..12];

    private async Task RecordSafeAsync(ToolCall call)
    {
        try
        {
            await log.RecordAsync(call, CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            Log.RecordFailed(logger, ex, call.Tool);
        }
    }

    private static partial class Log
    {
        [LoggerMessage(Level = LogLevel.Warning, Message = "Could not record the {Tool} call in tool_call")]
        public static partial void RecordFailed(ILogger logger, Exception exception, string tool);
    }
}
