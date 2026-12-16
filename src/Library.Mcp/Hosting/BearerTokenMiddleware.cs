using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Options;

namespace Library.Mcp.Hosting;

/// <summary>Static shared secret for the LAN. Compared in constant time; /healthz and everything outside /mcp stay open.</summary>
internal sealed class BearerTokenMiddleware(RequestDelegate next, IOptions<McpOptions> options)
{
    private readonly byte[] expected = Encoding.UTF8.GetBytes(options.Value.BearerToken);

    public Task InvokeAsync(HttpContext context)
    {
        if (!context.Request.Path.StartsWithSegments("/mcp"))
        {
            return next(context);
        }

        var header = context.Request.Headers.Authorization.ToString();
        const string scheme = "Bearer ";
        if (header.StartsWith(scheme, StringComparison.OrdinalIgnoreCase)
            && CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(header.AsSpan(scheme.Length).Trim().ToString()), expected))
        {
            return next(context);
        }

        context.Response.StatusCode = StatusCodes.Status401Unauthorized;
        context.Response.Headers.WWWAuthenticate = "Bearer";
        return Task.CompletedTask;
    }
}
