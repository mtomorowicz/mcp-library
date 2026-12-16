using System.Text.Json;

namespace Library.Mcp.Hosting;

/// <summary>
/// Records the initialize handshake as the start of a session. In stateless mode the transport answers initialize on its
/// own, before filters or handlers run, so the request body is peeked here; it is small and buffered, and anything that is
/// not a JSON-RPC initialize request passes through untouched.
/// </summary>
internal sealed class InitializeLogMiddleware(RequestDelegate next)
{
    private const long MaxPeekBytes = 64 * 1024;

    public async Task InvokeAsync(HttpContext context, UsageRecorder recorder)
    {
        if (HttpMethods.IsPost(context.Request.Method) && context.Request.Path.StartsWithSegments("/mcp") && context.Request.ContentLength is null or <= MaxPeekBytes)
        {
            var initialize = await PeekInitializeAsync(context).ConfigureAwait(false);
            if (initialize is { } handshake)
            {
                await recorder.RecordInitializeAsync(handshake.ClientInfo, handshake.ProtocolVersion).ConfigureAwait(false);
            }
        }

        await next(context).ConfigureAwait(false);
    }

    private static async Task<(JsonElement? ClientInfo, string? ProtocolVersion)?> PeekInitializeAsync(HttpContext context)
    {
        context.Request.EnableBuffering();
        try
        {
            using var document = await JsonDocument.ParseAsync(context.Request.Body, cancellationToken: context.RequestAborted).ConfigureAwait(false);
            if (document.RootElement.ValueKind == JsonValueKind.Object
                && document.RootElement.TryGetProperty("method", out var method) && method.ValueEquals("initialize"))
            {
                if (!document.RootElement.TryGetProperty("params", out var p) || p.ValueKind != JsonValueKind.Object)
                {
                    return (null, null);
                }

                return (
                    p.TryGetProperty("clientInfo", out var info) ? info.Clone() : null,
                    p.TryGetProperty("protocolVersion", out var version) && version.ValueKind == JsonValueKind.String ? version.GetString() : null);
            }

            return null;
        }
        catch (JsonException)
        {
            return null;
        }
        finally
        {
            context.Request.Body.Position = 0;
        }
    }
}
