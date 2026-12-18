using Library.Core.Abstractions;
using Library.Infrastructure.Indexing;
using Library.Infrastructure.Postgres;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Testcontainers.PostgreSql;

namespace Library.Web.Tests;

/// <summary>One Postgres, a data root with the two fixture books indexed, a model server that says it is healthy, and a signed-in browser.</summary>
public sealed class WebFixture : IAsyncLifetime
{
    public const string Alice = "alice-s-adventures-in-wonderland";

    private readonly PostgreSqlContainer postgres = new PostgreSqlBuilder("pgvector/pgvector:0.8.7-pg17-bookworm").Build();
    private WebApplication? models;

    public string DataRoot { get; } = Directory.CreateTempSubdirectory("web-test-").FullName;

    public string ConnectionString => postgres.GetConnectionString();

    public Uri Models { get; private set; } = null!;

    internal WebFactory Factory { get; private set; } = null!;

    /// <summary>Shared, because sign-ins are limited per minute.</summary>
    public HttpClient Browser { get; private set; } = null!;

    public async Task InitializeAsync()
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        models = builder.Build();
        models.MapGet("/health", () => Results.Ok());
        await Task.WhenAll(postgres.StartAsync(), models.StartAsync());
        Models = new Uri(models.Urls.Single());

        CopyDirectory(Path.Combine(Fixtures.Root, "md"), Path.Combine(DataRoot, "md"));
        Factory = new WebFactory(ConnectionString, DataRoot, Models);
        await IndexAsync(Factory);
        var store = Factory.Services.GetRequiredService<ILibraryStore>();
        var alice = (await store.GetBookAsync(Alice, CancellationToken.None))!;
        await store.SetBookSummaryAsync(alice.Id, "A girl follows a rabbit.", ["classic-ai"], new float[1024], "BAAI/bge-m3", CancellationToken.None);
        Browser = await Factory.SignedInAsync();
    }

    public async Task DisposeAsync()
    {
        Browser.Dispose();
        await Factory.DisposeAsync();
        await models!.DisposeAsync();
        await postgres.DisposeAsync();
        Directory.Delete(DataRoot, recursive: true);
    }

    /// <summary>A database and a data root of its own with both fixture books, for a test that changes them.</summary>
    internal async Task<Shelf> CreateShelfAsync(Action<WebFactory>? configure = null)
    {
        var database = await CreateDatabaseAsync();
        var dataRoot = Directory.CreateTempSubdirectory("web-shelf-").FullName;
        CopyDirectory(Path.Combine(Fixtures.Root, "md"), Path.Combine(dataRoot, "md"));
        var factory = new WebFactory(database, dataRoot, Models);
        configure?.Invoke(factory);
        await IndexAsync(factory);
        return new Shelf(factory, database, dataRoot, await factory.SignedInAsync());
    }

    private static async Task IndexAsync(WebFactory factory)
    {
        factory.Services.GetRequiredService<MigrationRunner>().Run();
        var reports = await factory.Services.GetRequiredService<BookIndexer>().IndexAsync(null, force: false, CancellationToken.None);
        reports.ShouldAllBe(r => r.Error == null);
    }

    /// <summary>An empty database on the same server.</summary>
    public async Task<string> CreateDatabaseAsync()
    {
        var name = "web_" + Guid.NewGuid().ToString("N");
        await ExecuteAsync(ConnectionString, $"CREATE DATABASE {name}");
        return new NpgsqlConnectionStringBuilder(ConnectionString) { Database = name }.ConnectionString;
    }

    public static async Task ExecuteAsync(string database, string sql)
    {
        await using var connection = new NpgsqlConnection(database);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync();
    }

    private static void CopyDirectory(string source, string target)
    {
        Directory.CreateDirectory(target);
        foreach (var file in Directory.GetFiles(source))
        {
            File.Copy(file, Path.Combine(target, Path.GetFileName(file)));
        }

        foreach (var directory in Directory.GetDirectories(source))
        {
            CopyDirectory(directory, Path.Combine(target, Path.GetFileName(directory)));
        }
    }
}

internal sealed record Shelf(WebFactory Factory, string Database, string DataRoot, HttpClient Browser) : IAsyncDisposable
{
    public async ValueTask DisposeAsync()
    {
        Browser.Dispose();
        await Factory.DisposeAsync();
        Directory.Delete(DataRoot, recursive: true);
    }
}

[CollectionDefinition(Name)]
public sealed class SharedWeb : ICollectionFixture<WebFixture>
{
    public const string Name = "web";
}

internal static class Fixtures
{
    public static string Root { get; } = Locate();

    private static string Locate()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
        {
            var candidate = Path.Combine(directory.FullName, "tests", "fixtures");
            if (Directory.Exists(candidate))
            {
                return candidate;
            }
        }

        throw new DirectoryNotFoundException("tests/fixtures not found above " + AppContext.BaseDirectory);
    }
}
