using Library.Core.Abstractions;
using Library.Core.Model;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Library.Mcp.Tests.Hosting;

/// <summary>Boots the real host against a test database with both TEI clients replaced by deterministic fakes.</summary>
internal sealed class LibraryMcpFactory(string? connectionString, int embeddingDimensions, string? dataRoot = null, string token = LibraryMcpFactory.Token) : WebApplicationFactory<Program>
{
    public const string Token = "test-token-0123456789abcdef";

    public const string ReaderUrl = "http://shelf.test:8322";

    public string ProxyAddress { get; init; } = "";

    /// <summary>Stands in for the embedding server; by default one that always answers.</summary>
    public IEmbeddingClient? Embeddings { get; init; }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Testing");
        builder.UseSetting("Mcp:BearerToken", token);
        builder.UseSetting("Mcp:ProxyAddress", ProxyAddress);
        builder.UseSetting("Search:ReaderUrl", ReaderUrl);
        if (connectionString is not null)
        {
            builder.UseSetting("Library:ConnectionString", connectionString);
        }

        if (dataRoot is not null)
        {
            builder.UseSetting("Library:DataRoot", dataRoot);
        }

        builder.ConfigureTestServices(services =>
        {
            services.RemoveAll<IEmbeddingClient>();
            services.AddSingleton(Embeddings ?? new HashedEmbeddingClient(embeddingDimensions));
            services.RemoveAll<IRerankClient>();
            services.AddSingleton<IRerankClient, OverlapRerankClient>();
        });
    }

    /// <summary>A fixed-dimension vector derived from the text, so equal texts are near and the dense channel is deterministic.</summary>
    internal sealed class HashedEmbeddingClient(int dimensions) : IEmbeddingClient
    {
        /// <summary>A query carrying this marker simulates an unreachable embedding server.</summary>
        public const string Outage = "[[embed-outage]]";

        /// <summary>A server that accepts the connection and never answers: the resilience handler gives up with its own exception.</summary>
        public const string Hang = "[[embed-hang]]";

        /// <summary>After enough failures the handler stops calling the server at all.</summary>
        public const string OpenCircuit = "[[embed-open-circuit]]";

        public Task<IReadOnlyList<ReadOnlyMemory<float>>> EmbedAsync(IReadOnlyList<string> texts, CancellationToken cancellationToken)
        {
            Exception? failure =
                texts.Any(t => t.Contains(Outage, StringComparison.Ordinal)) ? new HttpRequestException("connection refused")
                : texts.Any(t => t.Contains(Hang, StringComparison.Ordinal)) ? new Polly.Timeout.TimeoutRejectedException("The operation didn't complete within the allowed timeout of '00:00:10'.")
                : texts.Any(t => t.Contains(OpenCircuit, StringComparison.Ordinal)) ? new Polly.CircuitBreaker.BrokenCircuitException("The circuit is now open and is not allowing calls.")
                : null;
            return failure is null
                ? Task.FromResult<IReadOnlyList<ReadOnlyMemory<float>>>(texts.Select(Embed).ToList())
                : Task.FromException<IReadOnlyList<ReadOnlyMemory<float>>>(failure);
        }

        private ReadOnlyMemory<float> Embed(string text)
        {
            var vector = new float[dimensions];
            foreach (var word in text.Split(' ', StringSplitOptions.RemoveEmptyEntries))
            {
                vector[Math.Abs(string.GetHashCode(word, StringComparison.OrdinalIgnoreCase)) % dimensions] += 1;
            }

            var norm = MathF.Sqrt(vector.Sum(v => v * v));
            return norm == 0 ? new float[dimensions] : vector.Select(v => v / norm).ToArray();
        }
    }

    /// <summary>Scores by shared words with the query; good enough to make rerank ordering observable.</summary>
    private sealed class OverlapRerankClient : IRerankClient
    {
        public Task<IReadOnlyList<RerankScore>> RerankAsync(string query, IReadOnlyList<string> documents, CancellationToken cancellationToken)
        {
            var terms = query.Split(' ', StringSplitOptions.RemoveEmptyEntries).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var scores = documents
                .Select((d, i) => new RerankScore(i, d.Split(' ', StringSplitOptions.RemoveEmptyEntries).Count(terms.Contains)))
                .OrderByDescending(s => s.Score)
                .ThenBy(s => s.Index)
                .ToList();
            return Task.FromResult<IReadOnlyList<RerankScore>>(scores);
        }
    }
}
