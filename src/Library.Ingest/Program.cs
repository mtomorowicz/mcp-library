using System.CommandLine;
using Library.Infrastructure.Configuration;
using Library.Ingest;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Console;

// The container starts in the data root, not beside the binaries, so appsettings.json is found only with an explicit content root.
var builder = Host.CreateApplicationBuilder(new HostApplicationBuilderSettings { Args = args, ContentRootPath = AppContext.BaseDirectory });
builder.Configuration.AddEnvironmentAliases(
    ("PG_CONNECTION", "Library:ConnectionString"),
    ("LITELLM_URL", "Summaries:BaseUrl"),
    ("LITELLM_MODEL", "Summaries:Model"),
    ("LITELLM_API_KEY", "Summaries:ApiKey"),
    ("LIBRARY_HOSTNAME", "Mdns:Hostname"),
    ("BIND_ADDRESS", "Mdns:Address"));
builder.Services.AddLibraryInfrastructure(builder.Configuration);
builder.Services.AddLibraryMdns(builder.Configuration);
builder.Logging.AddFilter("System.Net.Http", LogLevel.Warning);
// Standard output carries only the command's result, so a report or the candidates JSON can be redirected into a file.
builder.Services.Configure<ConsoleLoggerOptions>(options => options.LogToStandardErrorThreshold = LogLevel.Trace);

using var host = builder.Build();
// Long enough for the worker to stop its converter and put the job back; library-worker's stop_grace_period is longer still.
return await IngestCli.Build(host.Services).Parse(args).InvokeAsync(new InvocationConfiguration { ProcessTerminationTimeout = TimeSpan.FromSeconds(20) });
