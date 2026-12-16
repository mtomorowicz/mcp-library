using Library.Infrastructure.Configuration;
using Library.Infrastructure.Postgres;
using Library.Ingest;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

var builder = Host.CreateApplicationBuilder(args);
builder.Configuration.AddEnvironmentAliases(
    ("PG_CONNECTION", "Library:ConnectionString"),
    ("LITELLM_URL", "Summaries:BaseUrl"),
    ("LITELLM_MODEL", "Summaries:Model"),
    ("LITELLM_API_KEY", "Summaries:ApiKey"));
builder.Services.AddLibraryInfrastructure(builder.Configuration);
builder.Logging.AddFilter("System.Net.Http", LogLevel.Warning);

using var host = builder.Build();
host.Services.GetRequiredService<MigrationRunner>().Run();

return await IngestCli.Build(host.Services).Parse(args).InvokeAsync();
