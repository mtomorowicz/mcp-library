using Dapper;
using Npgsql;
using Testcontainers.PostgreSql;

namespace Library.Mcp.Tests.Hosting;

public sealed class HostStartupTests : IAsyncLifetime
{
    private readonly PostgreSqlContainer postgres = new PostgreSqlBuilder("pgvector/pgvector:0.8.7-pg17-bookworm").Build();

    public Task InitializeAsync() => postgres.StartAsync();

    public Task DisposeAsync() => postgres.DisposeAsync().AsTask();

    [Fact]
    public async Task Starts_applies_migrations_and_accepts_matching_dimensions()
    {
        await using var factory = new LibraryMcpFactory(postgres.GetConnectionString(), embeddingDimensions: 1024);

        using var client = factory.CreateClient();

        await using var connection = new NpgsqlConnection(postgres.GetConnectionString());
        var applied = await connection.ExecuteScalarAsync<long>("select count(*) from schemaversions");
        applied.ShouldBeGreaterThanOrEqualTo(1);
    }

    [Fact]
    public async Task Refuses_to_start_when_embedding_dimensions_differ()
    {
        await using var factory = new LibraryMcpFactory(postgres.GetConnectionString(), embeddingDimensions: 768);

        var ex = Should.Throw<InvalidOperationException>(() => factory.CreateClient());
        ex.Message.ShouldContain("768");
    }

    [Fact]
    public async Task Starts_without_the_embedding_server_and_says_so_in_its_health_report()
    {
        var embeddings = new NoServer();
        await using var factory = new LibraryMcpFactory(postgres.GetConnectionString(), embeddingDimensions: 1024) { Embeddings = embeddings };

        // The model was asked for at start-up, found away, and the host started all the same.
        using var client = factory.CreateClient();
        embeddings.Calls.ShouldBeGreaterThan(0);
        using var response = await client.GetAsync("/healthz");

        // The model servers of a test are not there either way: what is away is named and the host is not called down for it.
        response.StatusCode.ShouldBe(System.Net.HttpStatusCode.OK);
        var body = System.Text.Json.JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement;
        body.GetProperty("status").GetString().ShouldBe("Degraded");
        body.GetProperty("checks").GetProperty("postgres").GetProperty("status").GetString().ShouldBe("Healthy");
        body.GetProperty("checks").GetProperty("tei-embed").GetProperty("status").GetString().ShouldBe("Degraded");
    }

    private sealed class NoServer : Library.Core.Abstractions.IEmbeddingClient
    {
        private int calls;

        public int Calls => Volatile.Read(ref calls);

        public Task<IReadOnlyList<ReadOnlyMemory<float>>> EmbedAsync(IReadOnlyList<string> texts, CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref calls);
            return Task.FromException<IReadOnlyList<ReadOnlyMemory<float>>>(new HttpRequestException("connection refused"));
        }
    }

    [Fact]
    public async Task Refuses_to_start_without_a_connection_string()
    {
        await using var factory = new LibraryMcpFactory(connectionString: null, embeddingDimensions: 1024);

        var ex = Should.Throw<Exception>(() => factory.CreateClient());
        ex.ToString().ShouldContain("ConnectionString");
    }
}
