using System.Net;
using System.Text;
using Microsoft.AspNetCore.Http;
using Npgsql;

namespace Library.Mcp.Tests.Hosting;

/// <summary>Without a session id the usage log tells clients apart by address, so it shows whose forwarded header is believed.</summary>
[Collection(McpServerTests.Name)]
public sealed class ProxyTests(McpServerFixture server)
{
    private const string Proxy = "10.213.80.250";

    [Theory]
    [InlineData(Proxy, 2)]
    [InlineData("::ffff:" + Proxy, 2)]
    [InlineData("10.213.80.1", 1)]
    [InlineData("192.168.1.20", 1)]
    public async Task Only_the_proxy_can_say_who_the_client_is(string sender, int clients)
    {
        await using var factory = new LibraryMcpFactory(server.ConnectionString, 1024) { ProxyAddress = Proxy };
        var name = "proxy-test-" + Guid.NewGuid().ToString("N");

        foreach (var client in new[] { "203.0.113.1", "203.0.113.2" })
        {
            var body = Encoding.UTF8.GetBytes("""{"jsonrpc":"2.0","id":1,"method":"initialize","params":{"protocolVersion":"2025-06-18","capabilities":{},"clientInfo":{"name":"NAME","version":"1"}}}""".Replace("NAME", name, StringComparison.Ordinal));
            var context = await factory.Server.SendAsync(c =>
            {
                c.Connection.RemoteIpAddress = IPAddress.Parse(sender);
                c.Request.Method = HttpMethods.Post;
                c.Request.Path = "/mcp";
                c.Request.ContentType = "application/json";
                c.Request.ContentLength = body.Length;
                c.Request.Body = new MemoryStream(body);
                c.Request.Headers.Accept = "application/json, text/event-stream";
                c.Request.Headers.Authorization = "Bearer " + LibraryMcpFactory.Token;
                c.Request.Headers["X-Forwarded-For"] = client;
            });
            context.Response.StatusCode.ShouldBe(StatusCodes.Status200OK);
        }

        await using var connection = new NpgsqlConnection(server.ConnectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand("SELECT count(DISTINCT session_key) FROM tool_call WHERE client_name = $1", connection) { Parameters = { new() { Value = name } } };
        (await command.ExecuteScalarAsync()).ShouldBe((long)clients);
    }
}
