using Library.Core.Abstractions;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Library.Mcp.Tests.Hosting;

/// <summary>Boots the real host against a test database with the embedding server replaced by a fixed-dimension fake.</summary>
internal sealed class LibraryMcpFactory(string? connectionString, int embeddingDimensions) : WebApplicationFactory<Program>
{
    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Testing");
        if (connectionString is not null)
        {
            builder.UseSetting("Library:ConnectionString", connectionString);
        }

        builder.ConfigureTestServices(services =>
        {
            services.RemoveAll<IEmbeddingClient>();
            services.AddSingleton<IEmbeddingClient>(new FixedDimensionClient(embeddingDimensions));
        });
    }

    private sealed class FixedDimensionClient(int dimensions) : IEmbeddingClient
    {
        public Task<IReadOnlyList<ReadOnlyMemory<float>>> EmbedAsync(IReadOnlyList<string> texts, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<ReadOnlyMemory<float>>>(texts.Select(_ => new ReadOnlyMemory<float>(new float[dimensions])).ToList());
    }
}
