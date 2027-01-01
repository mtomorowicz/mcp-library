using System.Net;
using System.Text.Json;
using Library.Infrastructure;
using Library.Infrastructure.Configuration;
using Library.Infrastructure.Postgres;
using Library.Infrastructure.Telemetry;
using Library.Mcp.Hosting;
using Library.Mcp.Tools;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Options;
using Npgsql;
using OpenTelemetry.Metrics;
using OpenTelemetry.Resources;
using OpenTelemetry.Trace;

var builder = WebApplication.CreateBuilder(args);
builder.Configuration.AddEnvironmentAliases(
    ("PG_CONNECTION", "Library:ConnectionString"),
    ("LIBRARY_TOKEN", "Mcp:BearerToken"),
    ("WEB_URL", "Search:ReaderUrl"));

builder.Services.AddLibraryInfrastructure(builder.Configuration);
builder.Services.AddEmbeddingModelCheck();
builder.Services.AddOptions<McpOptions>()
    .Bind(builder.Configuration.GetSection(McpOptions.Section))
    .ValidateDataAnnotations()
    .Validate(o => string.IsNullOrEmpty(o.ProxyAddress) || IPAddress.TryParse(o.ProxyAddress, out _), "Mcp:ProxyAddress is not an IP address")
    .ValidateOnStart();
builder.Services.AddOptions<ForwardedHeadersOptions>().Configure<IOptions<McpOptions>>((headers, options) =>
{
    if (!string.IsNullOrEmpty(options.Value.ProxyAddress))
    {
        headers.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto;
        // Loopback is trusted by default.
        headers.KnownIPNetworks.Clear();
        headers.KnownProxies.Clear();
        headers.KnownProxies.Add(IPAddress.Parse(options.Value.ProxyAddress));
    }
});

builder.Services.TryAddSingleton(TimeProvider.System);
builder.Services.AddHttpContextAccessor();
builder.Services.AddSingleton<UsageRecorder>();
builder.Services.AddSingleton<ShelfInstructions>();
builder.Services.AddSingleton<IndexStatisticsRefresher>();
builder.Services.AddHostedService(sp => sp.GetRequiredService<IndexStatisticsRefresher>());
builder.Services.AddMcpServer(options =>
    {
        options.ServerInfo = new() { Name = "mcp-library", Version = ReleaseVersion.Current };
    })
    .WithHttpTransport(options =>
    {
        options.Stateless = true;
        options.ConfigureSessionOptions = async (context, options, cancellationToken) =>
            options.ServerInstructions = await context.RequestServices.GetRequiredService<ShelfInstructions>().GetAsync(cancellationToken);
    })
    .WithTools<LibraryTools>(JsonSerializerOptions.Web)
    .WithResources<LibraryResources>()
    .WithRequestFilters(f => f.AddCallToolFilter(next => (context, ct) => context.Services!.GetRequiredService<UsageRecorder>().WrapCallTool(next)(context, ct)));

// Without a model server the tools that need none still answer, so the container stays healthy and says which one is away.
builder.Services.AddLibraryHealthChecks(modelServerDown: HealthStatus.Degraded);

// Exporting with no collector configured would only log connection failures every few seconds.
var otlpEndpoint = builder.Configuration["OTEL_EXPORTER_OTLP_ENDPOINT"];
var telemetry = builder.Services.AddOpenTelemetry()
    .ConfigureResource(r => r.AddService("library-mcp"))
    .WithTracing(t =>
    {
        t.AddAspNetCoreInstrumentation(o => o.Filter = ctx => !ctx.Request.Path.StartsWithSegments("/healthz"))
            .AddHttpClientInstrumentation()
            .AddNpgsql()
            .AddSource("Experimental.ModelContextProtocol");
        if (otlpEndpoint is not null)
        {
            t.AddOtlpExporter();
        }
    })
    .WithMetrics(m =>
    {
        m.AddAspNetCoreInstrumentation()
            .AddHttpClientInstrumentation()
            .AddNpgsqlInstrumentation()
            .AddMeter(LibraryMetrics.MeterName, "Experimental.ModelContextProtocol");
        if (otlpEndpoint is not null)
        {
            m.AddOtlpExporter();
        }
    });

var app = builder.Build();
app.Services.GetRequiredService<MigrationRunner>().Run();

app.UseForwardedHeaders();
app.UseMiddleware<BearerTokenMiddleware>();
app.UseMiddleware<InitializeLogMiddleware>();
app.MapHealthz();
app.MapMcp("/mcp");

await app.RunAsync();

public partial class Program;
