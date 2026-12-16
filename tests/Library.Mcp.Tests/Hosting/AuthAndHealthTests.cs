using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;

namespace Library.Mcp.Tests.Hosting;

[Collection(McpServerTests.Name)]
public sealed class AuthAndHealthTests(McpServerFixture server)
{
    [Theory]
    [InlineData(null)]
    [InlineData("wrong-token-0123456789abcdef")]
    public async Task Mcp_endpoint_rejects_missing_or_wrong_bearer_tokens(string? token)
    {
        using var http = server.Factory.CreateClient();
        if (token is not null)
        {
            http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        }

        using var response = await http.PostAsJsonAsync("/mcp", new { jsonrpc = "2.0", id = 1, method = "ping" });

        response.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        response.Headers.WwwAuthenticate.ToString().ShouldBe("Bearer");

        var ex = await Should.ThrowAsync<Exception>(async () =>
        {
            await using var client = await server.ConnectAsync(token);
        });
        ex.ToString().ShouldContain("401");
    }

    [Fact]
    public async Task Health_endpoint_is_open_and_names_each_dependency()
    {
        using var http = server.Factory.CreateClient();

        using var response = await http.GetAsync("/healthz");

        // Postgres is up; the TEI fakes are not HTTP services, so the overall status is Unhealthy. Both facts must be visible.
        response.StatusCode.ShouldNotBe(HttpStatusCode.Unauthorized);
        var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement;
        var checks = body.GetProperty("checks");
        checks.GetProperty("postgres").GetProperty("status").GetString().ShouldBe("Healthy");
        checks.GetProperty("tei-embed").GetProperty("status").GetString().ShouldBe("Unhealthy");
        checks.GetProperty("tei-rerank").GetProperty("status").GetString().ShouldBe("Unhealthy");
        body.GetProperty("status").GetString().ShouldBe("Unhealthy");
    }

    [Fact]
    public void Server_refuses_to_start_without_a_bearer_token()
    {
        // Migrations run before options validation, so the database must be reachable for the validation failure to be the one reported.
        using var factory = new LibraryMcpFactory(server.ConnectionString, embeddingDimensions: 1024, token: "");

        var ex = Should.Throw<Exception>(() => factory.CreateClient());
        ex.ToString().ShouldContain("BearerToken");
    }
}
