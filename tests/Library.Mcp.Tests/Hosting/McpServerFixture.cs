using Library.Infrastructure.Indexing;
using Microsoft.Extensions.DependencyInjection;
using ModelContextProtocol.Client;
using Testcontainers.PostgreSql;

namespace Library.Mcp.Tests.Hosting;

/// <summary>One Postgres, one host and the two fixture books indexed, shared by every tool test.</summary>
public sealed class McpServerFixture : IAsyncLifetime
{
    private readonly PostgreSqlContainer postgres = new PostgreSqlBuilder("pgvector/pgvector:0.8.7-pg17-bookworm").Build();

    public string DataRoot { get; } = Directory.CreateTempSubdirectory("mcp-test-").FullName;

    public string ConnectionString => postgres.GetConnectionString();

    internal LibraryMcpFactory Factory { get; private set; } = null!;

    public McpClient Client { get; private set; } = null!;

    public async Task InitializeAsync()
    {
        await postgres.StartAsync();
        CopyDirectory(Path.Combine(Fixtures.Root, "md"), Path.Combine(DataRoot, "md"));
        Factory = new LibraryMcpFactory(postgres.GetConnectionString(), embeddingDimensions: 1024, DataRoot);
        _ = Factory.Server;
        var reports = await Factory.Services.GetRequiredService<BookIndexer>().IndexAsync(null, force: false, CancellationToken.None);
        reports.Count.ShouldBe(2);
        reports.ShouldAllBe(r => r.Error == null);
        Client = await ConnectAsync(LibraryMcpFactory.Token);
    }

    public async Task<McpClient> ConnectAsync(string? token)
    {
        var options = new HttpClientTransportOptions { Endpoint = new Uri(Factory.Server.BaseAddress, "/mcp") };
        if (token is not null)
        {
            options.AdditionalHeaders = new Dictionary<string, string> { ["Authorization"] = "Bearer " + token };
        }

        return await McpClient.CreateAsync(new HttpClientTransport(options, Factory.CreateClient(), loggerFactory: null, ownsHttpClient: true), cancellationToken: CancellationToken.None);
    }

    public async Task DisposeAsync()
    {
        await Client.DisposeAsync();
        await Factory.DisposeAsync();
        await postgres.DisposeAsync();
        Directory.Delete(DataRoot, recursive: true);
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

[CollectionDefinition(Name)]
public sealed class McpServerTests : ICollectionFixture<McpServerFixture>
{
    public const string Name = "mcp-server";
}

internal static class Fixtures
{
    public static string Root { get; } = Locate();

    private static string Locate()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null)
        {
            var candidate = Path.Combine(directory.FullName, "tests", "fixtures");
            if (Directory.Exists(candidate))
            {
                return candidate;
            }

            directory = directory.Parent;
        }

        throw new DirectoryNotFoundException("tests/fixtures not found above " + AppContext.BaseDirectory);
    }
}
