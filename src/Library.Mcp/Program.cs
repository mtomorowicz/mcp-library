using Library.Infrastructure.Configuration;
using Library.Infrastructure.Postgres;

var builder = WebApplication.CreateBuilder(args);
builder.Configuration.AddEnvironmentAliases(
    ("PG_CONNECTION", "Library:ConnectionString"),
    ("LIBRARY_TOKEN", "Mcp:BearerToken"));
builder.Services.AddLibraryInfrastructure(builder.Configuration);

var app = builder.Build();
app.Services.GetRequiredService<MigrationRunner>().Run();

await app.RunAsync();
