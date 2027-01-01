using System.Text.Json;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;

namespace Library.Mcp.Hosting;

internal static class HealthEndpoint
{
    /// <summary>Per-dependency status, so the answer says which of Postgres, tei-embed or tei-rerank is down. Degraded answers 200.</summary>
    public static IEndpointConventionBuilder MapHealthz(this IEndpointRouteBuilder endpoints) =>
        endpoints.MapHealthChecks("/healthz", new HealthCheckOptions
        {
            ResponseWriter = static async (context, report) =>
            {
                context.Response.ContentType = "application/json";
                var body = new
                {
                    status = report.Status.ToString(),
                    checks = report.Entries.ToDictionary(e => e.Key, e => new { status = e.Value.Status.ToString(), e.Value.Description, durationMs = Math.Round(e.Value.Duration.TotalMilliseconds) }),
                };
                await JsonSerializer.SerializeAsync(context.Response.Body, body, JsonSerializerOptions.Web, context.RequestAborted);
            },
        });
}
