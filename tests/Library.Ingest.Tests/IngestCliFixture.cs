using System.Security.Cryptography;
using System.Text;
using Library.Core.Abstractions;
using Library.Core.Model;
using Library.Infrastructure.Configuration;
using Library.Infrastructure.Postgres;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Npgsql;
using Testcontainers.PostgreSql;

namespace Library.Ingest.Tests;

/// <summary>A Postgres container, a temporary data root seeded with the Markdown fixtures, and the CLI wired to a fake embedder.</summary>
public sealed class IngestCliFixture : IAsyncLifetime
{
    private readonly PostgreSqlContainer postgres = new PostgreSqlBuilder("pgvector/pgvector:0.8.7-pg17-bookworm")
        .WithDatabase("library").WithUsername("library").WithPassword("library").Build();

    public string DataRoot { get; } = Directory.CreateTempSubdirectory("ingest-cli-").FullName;

    public string FixturesRoot { get; } = LocateFixtures();

    public ServiceProvider Services { get; private set; } = null!;

    public async Task InitializeAsync()
    {
        await postgres.StartAsync();
        CopyDirectory(Path.Combine(FixturesRoot, "md"), Path.Combine(DataRoot, "md"));

        Services = BuildServices(postgres.GetConnectionString(), DataRoot);
        Services.GetRequiredService<MigrationRunner>().Run();
    }

    /// <summary>An empty database beside the shared one, for a test that needs its own schema state.</summary>
    public async Task<string> CreateDatabaseAsync()
    {
        var name = "cli_" + Guid.NewGuid().ToString("N")[..8];
        await using var connection = new NpgsqlConnection(postgres.GetConnectionString());
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand($"CREATE DATABASE {name}", connection);
        await command.ExecuteNonQueryAsync();
        return new NpgsqlConnectionStringBuilder(postgres.GetConnectionString()) { Database = name }.ConnectionString;
    }

    /// <summary>The CLI's services with every model faked; <paramref name="configure"/> replaces more of them, <paramref name="settings"/> adds configuration.</summary>
    public static ServiceProvider BuildServices(string connectionString, string dataRoot, Action<IServiceCollection>? configure = null, Dictionary<string, string?>? settings = null)
    {
        var values = new Dictionary<string, string?>
        {
            ["Library:ConnectionString"] = connectionString,
            ["Library:DataRoot"] = dataRoot,
            ["Models:EmbedUrl"] = "http://localhost:1",
            ["Models:RerankUrl"] = "http://localhost:2",
            ["Summaries:BaseUrl"] = "http://localhost:3/v1/",
            ["Summaries:Model"] = "fake",
        };
        foreach (var (key, value) in settings ?? [])
        {
            values[key] = value;
        }

        var configuration = new ConfigurationBuilder().AddInMemoryCollection(values).Build();

        var services = new ServiceCollection();
        services.AddLogging(b => b.SetMinimumLevel(LogLevel.Warning));
        services.AddLibraryInfrastructure(configuration);
        services.AddLibraryMdns(configuration);
        services.RemoveAll<IEmbeddingClient>();
        services.AddSingleton<IEmbeddingClient, SeededEmbeddingClient>();
        services.RemoveAll<IRerankClient>();
        services.AddSingleton<IRerankClient, OverlapRerankClient>();
        services.RemoveAll<IChatCompletionClient>();
        services.AddSingleton<IChatCompletionClient, TitleEchoChatClient>();
        services.RemoveAll<IHardwareProbe>();
        services.AddSingleton<IHardwareProbe>(new FakeHardwareProbe());
        configure?.Invoke(services);
        return services.BuildServiceProvider();
    }

    public async Task DisposeAsync()
    {
        await Services.DisposeAsync();
        await postgres.DisposeAsync();
        Directory.Delete(DataRoot, recursive: true);
    }

    /// <summary>Runs one CLI invocation and captures what it printed.</summary>
    public Task<(int ExitCode, string Output)> RunAsync(params string[] args) => RunAsync(Services, args);

    public static Task<(int ExitCode, string Output)> RunAsync(IServiceProvider services, params string[] args) => RunAsync(services, args, CancellationToken.None);

    /// <summary>For a command that stays running: the token stops it.</summary>
    public static async Task<(int ExitCode, string Output)> RunAsync(IServiceProvider services, string[] args, CancellationToken cancellationToken)
    {
        var originalOut = Console.Out;
        var originalError = Console.Error;
        var writer = new StringWriter();
        Console.SetOut(writer);
        Console.SetError(writer);
        try
        {
            var exit = await IngestCli.Build(services).Parse(args).InvokeAsync(cancellationToken: cancellationToken);
            return (exit, writer.ToString());
        }
        finally
        {
            Console.SetOut(originalOut);
            Console.SetError(originalError);
        }
    }

    private static string LocateFixtures()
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

    /// <summary>One card, so that no test starts the real nvidia-smi.</summary>
    internal sealed class FakeHardwareProbe : IHardwareProbe
    {
        public static readonly Gpu Card = new(0, "GPU-11111111-1111-1111-1111-111111111111", "Test card", 24576, 4091, 20, 45);

        public Task<HardwareReport> ReadAsync(CancellationToken cancellationToken) => Task.FromResult(new HardwareReport(DateTimeOffset.UtcNow, [Card]));
    }

    /// <summary>Scores a document by how many query words it contains, so the rerank step is deterministic and needs no GPU.</summary>
    private sealed class OverlapRerankClient : IRerankClient
    {
        public Task<IReadOnlyList<RerankScore>> RerankAsync(string query, IReadOnlyList<string> documents, CancellationToken cancellationToken)
        {
            var words = query.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            var scores = documents
                .Select((d, i) => new RerankScore(i, words.Count(w => d.Contains(w, StringComparison.OrdinalIgnoreCase)) / (double)Math.Max(1, words.Length)))
                .OrderByDescending(s => s.Score)
                .ThenBy(s => s.Index)
                .ToList();
            return Task.FromResult<IReadOnlyList<RerankScore>>(scores);
        }
    }

    /// <summary>Summarises a chapter as its own title, so the generated index is predictable.</summary>
    private sealed class TitleEchoChatClient : IChatCompletionClient
    {
        public Task<string> CompleteAsync(string systemPrompt, string userPrompt, CancellationToken cancellationToken)
        {
            if (systemPrompt.StartsWith("You catalogue", StringComparison.Ordinal))
            {
                return Task.FromResult("{\"summary\": \"A catalogue entry.\", \"tags\": [\"classic-ai\"]}");
            }

            var chapterLine = userPrompt.Split('\n').First(l => l.StartsWith("Chapter ", StringComparison.Ordinal));
            return Task.FromResult("About " + chapterLine[(chapterLine.IndexOf(':', StringComparison.Ordinal) + 2)..]);
        }
    }

    internal sealed class SeededEmbeddingClient : IEmbeddingClient
    {
        public Task<IReadOnlyList<ReadOnlyMemory<float>>> EmbedAsync(IReadOnlyList<string> texts, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<ReadOnlyMemory<float>>>(texts.Select(Embed).ToList());

        private static ReadOnlyMemory<float> Embed(string text)
        {
            var random = new Random(BitConverter.ToInt32(SHA256.HashData(Encoding.UTF8.GetBytes(text)), 0));
            var vector = new float[1024];
            double norm = 0;
            for (var i = 0; i < vector.Length; i++)
            {
                vector[i] = (float)(random.NextDouble() * 2 - 1);
                norm += (double)vector[i] * vector[i];
            }

            var scale = (float)(1 / Math.Sqrt(norm));
            for (var i = 0; i < vector.Length; i++)
            {
                vector[i] *= scale;
            }

            return vector;
        }
    }
}

[CollectionDefinition(Name)]
public sealed class SharedIngestCli : ICollectionFixture<IngestCliFixture>
{
    public const string Name = "ingest-cli";
}
