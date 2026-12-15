using Library.Infrastructure.Configuration;
using Library.Infrastructure.Postgres;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

var builder = Host.CreateApplicationBuilder(args);
builder.Configuration.AddEnvironmentAliases(("PG_CONNECTION", "Library:ConnectionString"));
builder.Services.AddLibraryInfrastructure(builder.Configuration);

using var host = builder.Build();
host.Services.GetRequiredService<MigrationRunner>().Run();

Console.WriteLine("library-ingest: schema is current. Commands (convert, index, reindex, status) arrive in phase 2.");
return 0;
