using System.Net.Http.Headers;
using System.Text;
using Library.Core.Abstractions;
using Microsoft.Extensions.DependencyInjection;

namespace Library.Mcp.Tests.Hosting;

[Collection(McpServerTests.Name)]
public sealed class UsageRecordingTests(McpServerFixture server)
{
    [Fact]
    public async Task Every_tool_call_and_the_initialize_handshake_land_in_the_usage_log()
    {
        var since = DateTimeOffset.UtcNow.AddMinutes(-5);
        var query = "Recorded usage query " + Guid.NewGuid().ToString("N")[..6];

        // The SDK client speaks the handshake-less protocol revision; Claude Code still opens with initialize, sent here by hand.
        using var http = server.Factory.CreateClient();
        http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", LibraryMcpFactory.Token);
        http.DefaultRequestHeaders.Accept.ParseAdd("application/json, text/event-stream");
        const string initialize = """{"jsonrpc":"2.0","id":1,"method":"initialize","params":{"protocolVersion":"2025-06-18","capabilities":{},"clientInfo":{"name":"usage-test-client","version":"1.2"}}}""";
        using var response = await http.PostAsync(new Uri("/mcp", UriKind.Relative), new StringContent(initialize, Encoding.UTF8, "application/json"));
        response.EnsureSuccessStatusCode();

        await using var client = await server.ConnectAsync(LibraryMcpFactory.Token);
        var search = await client.CallToolAsync("search_library", new Dictionary<string, object?> { ["query"] = query, ["mode"] = "lexical", ["topK"] = 3 });
        search.IsError.ShouldNotBe(true);
        await client.CallToolAsync("read_section", new Dictionary<string, object?> { ["book"] = "flatland", ["chapter"] = 2 });

        // A request of megabytes is answered, and recorded by its beginning only.
        var longQuery = "Recorded long query " + Guid.NewGuid().ToString("N")[..6] + " " + string.Concat(Enumerable.Repeat("word ", 400_000));
        (await client.CallToolAsync("search_library", new Dictionary<string, object?> { ["query"] = longQuery, ["mode"] = "lexical" })).IsError.ShouldNotBe(true);

        // An older client names its revision in a header on every call after initialize.
        using var headerCall = new HttpRequestMessage(HttpMethod.Post, new Uri("/mcp", UriKind.Relative))
        {
            Content = new StringContent("""{"jsonrpc":"2.0","id":2,"method":"tools/call","params":{"name":"list_books","arguments":{}}}""", Encoding.UTF8, "application/json"),
        };
        headerCall.Headers.Add("MCP-Protocol-Version", "2025-06-18");
        using var headerResponse = await http.SendAsync(headerCall);
        headerResponse.EnsureSuccessStatusCode();

        var report = await server.Factory.Services.GetRequiredService<IUsageLog>().ReportAsync(since, TimeSpan.FromMinutes(10), includeUi: false, CancellationToken.None);

        report.Sessions.ShouldBeGreaterThanOrEqualTo(1);
        report.TopQueries.ShouldContain(q => string.Equals(q.Query, query, StringComparison.OrdinalIgnoreCase) && q.Calls == 1);
        var beginning = longQuery.Substring(0, 26);
        report.TopQueries.ShouldContain(q => q.Query.StartsWith(beginning, StringComparison.OrdinalIgnoreCase) && q.Query.Length <= 2001);
        report.SearchesFollowedByRead.ShouldBeGreaterThanOrEqualTo(1);
        report.PerDay.ShouldContain(r => r.Tool == "read_section" && r.Calls >= 1);
        report.PerDay.ShouldContain(r => r.Tool == "initialize" && r.Calls >= 1);
        report.PerProtocol.ShouldContain(p => p.ProtocolVersion == "2025-06-18" && p.Calls >= 1);
        client.NegotiatedProtocolVersion.ShouldNotBeNull();
        report.PerProtocol.ShouldContain(p => p.ProtocolVersion == client.NegotiatedProtocolVersion && p.Calls >= 2, $"versions seen: {string.Join(", ", report.PerProtocol.Select(p => p.ProtocolVersion + "=" + p.Calls))}");
    }
}
