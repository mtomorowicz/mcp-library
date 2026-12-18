using System.Net;
using Microsoft.AspNetCore.Http;

namespace Library.Web.Tests;

/// <summary>The sign-in limit counts per client address, so it shows whose forwarded header is believed.</summary>
[Collection(SharedWeb.Name)]
public sealed class ProxyTests(WebFixture web)
{
    private const string Proxy = "10.213.80.250";

    [Theory]
    [InlineData("192.168.1.20", Proxy)]
    // The gateway of the proxy network: where a request to a published port can come from.
    [InlineData("10.213.80.1", Proxy)]
    [InlineData("127.0.0.1", Proxy)]
    [InlineData(Proxy, "")]
    public async Task A_forwarded_address_from_anybody_but_the_proxy_is_ignored(string sender, string trusted)
    {
        await using var factory = CreateFactory(trusted);

        var statuses = await AttemptAsync(factory, sender, i => $"203.0.113.{i}");

        statuses[^1].ShouldBe(StatusCodes.Status429TooManyRequests);
    }

    [Fact]
    public async Task Behind_the_proxy_each_client_has_a_limit_of_its_own()
    {
        await using var factory = CreateFactory(Proxy);

        // Kestrel listens on IPv6 and shows an IPv4 sender as a mapped address.
        (await AttemptAsync(factory, "::ffff:" + Proxy, i => $"203.0.113.{i}")).ShouldNotContain(StatusCodes.Status429TooManyRequests);
        (await AttemptAsync(factory, Proxy, _ => "198.51.100.7"))[^1].ShouldBe(StatusCodes.Status429TooManyRequests);
    }

    [Theory]
    [InlineData("library.local", Proxy, "http://library.local/mcp")]
    [InlineData("library.local:8322", Proxy, "http://library.local:8321/mcp")]
    [InlineData("library.local", "", "http://library.local:8321/mcp")]
    public async Task The_command_for_claude_code_has_no_port_behind_the_proxy(string host, string trusted, string address)
    {
        await using var factory = CreateFactory(trusted);
        using var browser = await factory.SignedInAsync();
        using var request = new HttpRequestMessage(HttpMethod.Get, "/status");
        request.Headers.Host = host;

        using var response = await browser.SendAsync(request);

        (await response.Content.ReadAsStringAsync()).ShouldContain($"library {address} --header");
    }

    private WebFactory CreateFactory(string trusted) => new(web.ConnectionString, web.DataRoot, web.Models) { Settings = { ["Web:ProxyAddress"] = trusted } };

    private static async Task<List<int>> AttemptAsync(WebFactory factory, string sender, Func<int, string> forwardedFor)
    {
        var statuses = new List<int>();
        for (var i = 1; i <= 11; i++)
        {
            var context = await factory.Server.SendAsync(c =>
            {
                c.Connection.RemoteIpAddress = IPAddress.Parse(sender);
                c.Request.Method = HttpMethods.Post;
                c.Request.Path = "/login";
                c.Request.ContentType = "application/x-www-form-urlencoded";
                c.Request.Headers["X-Forwarded-For"] = forwardedFor(i);
            });
            statuses.Add(context.Response.StatusCode);
        }

        return statuses;
    }
}
