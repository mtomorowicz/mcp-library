using System.CommandLine;
using Library.Infrastructure.Configuration;
using Library.Ingest.Commands;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

var builder = Host.CreateApplicationBuilder(args);
builder.Configuration.AddEnvironmentAliases(("PG_CONNECTION", "Library:ConnectionString"));
builder.Services.AddLibraryInfrastructure(builder.Configuration);
builder.Logging.AddFilter("System.Net.Http", LogLevel.Warning);

using var host = builder.Build();

var root = new RootCommand("mcp-library ingest: convert books to Markdown and index them for search.");
root.Add(ConvertCommand.Create(host.Services));
root.Add(StatusCommand.Create(host.Services));

return await root.Parse(args).InvokeAsync();
