using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Library.Core.Abstractions;
using Library.Core.Model;
using Library.Infrastructure;

namespace Library.Web.Hosting;

/// <summary>
/// Writes searches and opened chapters to <c>tool_call</c> in the form of the MCP tools that do the same, under a client
/// name of their own, so that the usage report can tell people from agents. A failed write is logged and never fails the page.
/// </summary>
internal sealed partial class UiUsageRecorder(IUsageLog log, TimeProvider clock, ILogger<UiUsageRecorder> logger)
{
    public Task<SearchOutcome> SearchAsync(HttpContext http, SearchRequest request, Func<Task<SearchOutcome>> search) => RunAsync(
        http,
        "search_library",
        new { query = request.Query, topK = request.TopK, books = request.Books, mode = request.Mode.ToString().ToLowerInvariant() },
        search,
        outcome => (outcome.Hits.Sum(h => h.Excerpt.Length), JsonSerializer.Serialize(outcome.BooksMatched.Select(b => new { b.Slug, b.BestScore }), JsonSerializerOptions.Web)));

    public Task<IReadOnlyList<ChunkRecord>> ReadAsync(HttpContext http, string book, int chapter, int? chunk, Func<Task<IReadOnlyList<ChunkRecord>>> read) => RunAsync(
        http,
        "read_section",
        new { book, chapter, fromChunk = chunk },
        read,
        chunks => (chunks.Sum(c => c.Content.Length), null));

    private async Task<T> RunAsync<T>(HttpContext http, string tool, object arguments, Func<Task<T>> action, Func<T, (int Size, string? Books)> describe)
    {
        var at = clock.GetUtcNow();
        var started = clock.GetTimestamp();
        (int Size, string? Books)? result = null;
        try
        {
            var value = await action();
            result = describe(value);
            return value;
        }
        finally
        {
            await RecordAsync(new ToolCall(
                at, SessionKey(http), ToolCall.WebUi, ReleaseVersion.Current, tool, JsonSerializer.Serialize(arguments, JsonSerializerOptions.Web),
                result?.Size, result?.Books, (int)clock.GetElapsedTime(started).TotalMilliseconds, IsError: result is null));
        }
    }

    private async Task RecordAsync(ToolCall call)
    {
        try
        {
            await log.RecordAsync(call, CancellationToken.None);
        }
        catch (Exception ex)
        {
            Log.RecordFailed(logger, ex, call.Tool);
        }
    }

    private static string SessionKey(HttpContext http) =>
        "web:" + Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(FormattableString.Invariant($"{http.Connection.RemoteIpAddress}|{http.Request.Headers.UserAgent}"))))[..12];

    private static partial class Log
    {
        [LoggerMessage(Level = LogLevel.Warning, Message = "Could not record the {Tool} call in tool_call")]
        public static partial void RecordFailed(ILogger logger, Exception exception, string tool);
    }
}
