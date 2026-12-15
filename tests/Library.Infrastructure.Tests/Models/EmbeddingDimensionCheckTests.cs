using Library.Core.Abstractions;
using Library.Infrastructure.Configuration;
using Library.Infrastructure.Models;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace Library.Infrastructure.Tests.Models;

public sealed class EmbeddingDimensionCheckTests
{
    [Fact]
    public async Task Passes_when_dimensions_match()
    {
        var check = new EmbeddingDimensionCheck(
            new FixedDimensionClient(1024),
            Options.Create(new ModelsOptions()),
            NullLogger<EmbeddingDimensionCheck>.Instance);

        await Should.NotThrowAsync(() => check.StartAsync(CancellationToken.None));
    }

    [Fact]
    public async Task Fails_start_up_when_dimensions_differ()
    {
        var check = new EmbeddingDimensionCheck(
            new FixedDimensionClient(768),
            Options.Create(new ModelsOptions()),
            NullLogger<EmbeddingDimensionCheck>.Instance);

        var ex = await Should.ThrowAsync<InvalidOperationException>(() => check.StartAsync(CancellationToken.None));
        ex.Message.ShouldContain("768");
        ex.Message.ShouldContain("1024");
    }

    private sealed class FixedDimensionClient(int dimensions) : IEmbeddingClient
    {
        public Task<IReadOnlyList<ReadOnlyMemory<float>>> EmbedAsync(IReadOnlyList<string> texts, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<ReadOnlyMemory<float>>>(texts.Select(_ => new ReadOnlyMemory<float>(new float[dimensions])).ToList());
    }
}
