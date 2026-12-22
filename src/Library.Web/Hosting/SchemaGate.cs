using Library.Infrastructure;
using Library.Infrastructure.Postgres;
using Microsoft.AspNetCore.Authorization;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Npgsql;

namespace Library.Web.Hosting;

/// <summary>The database is there, but the MCP server or the worker has not brought it up to this release yet.</summary>
internal sealed class SchemaNotReadyException(SchemaVersions schema)
    : Exception($"The database is at version {schema.Database ?? "none"} and this release needs {schema.Expected}. library-mcp and library-worker update it when they start.");

/// <summary>This host never migrates, so it waits for a process that does. A newer schema is fine: a rolled-back release runs on one.</summary>
internal sealed class SchemaGate(MigrationRunner migrations, NpgsqlDataSource dataSource)
{
    private volatile bool ready;

    public async ValueTask EnsureReadyAsync(CancellationToken cancellationToken)
    {
        if (ready)
        {
            return;
        }

        var schema = await Task.Run(migrations.Inspect, cancellationToken);
        if (schema.State == SchemaState.DatabaseOlder)
        {
            throw new SchemaNotReadyException(schema);
        }

        // Connections opened before the first migration do not know the vector types it creates.
        await dataSource.ReloadTypesAsync(cancellationToken);
        ready = true;
    }
}

internal sealed class SchemaHealthCheck(SchemaGate gate) : IHealthCheck
{
    public async Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default)
    {
        try
        {
            await gate.EnsureReadyAsync(cancellationToken);
            return HealthCheckResult.Healthy();
        }
        catch (Exception ex) when (ex is SchemaNotReadyException || ServiceOutage.Identify(ex, cancellationToken) is not null)
        {
            return new HealthCheckResult(context.Registration.FailureStatus, ex is SchemaNotReadyException ? ex.Message : "The database does not answer", ex);
        }
    }
}

/// <summary>Turns "relation does not exist" into an explanation. Pages that say what is wrong stay reachable.</summary>
internal sealed class SchemaGateMiddleware(RequestDelegate next, SchemaGate gate)
{
    private static readonly PathString[] Open = ["/status", "/logout", "/_blazor", LoadEndpoint.Path];

    public async Task InvokeAsync(HttpContext context)
    {
        if (context.User.Identity?.IsAuthenticated == true && NeedsTheDatabase(context))
        {
            await gate.EnsureReadyAsync(context.RequestAborted);
        }

        await next(context);
    }

    // What a visitor without a session may have reads no book: the stylesheet, the scripts and the fonts, the
    // sign-in and problem pages, the health check. Without those the Status page would explain the wait unstyled.
    private static bool NeedsTheDatabase(HttpContext context) =>
        context.GetEndpoint()?.Metadata.GetMetadata<IAllowAnonymous>() is null
        && !Open.Any(p => context.Request.Path.StartsWithSegments(p));
}
