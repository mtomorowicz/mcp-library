using Library.Core.Abstractions;
using Library.Core.Chunking;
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
            Options.Create(new ChunkingOptions()),
            NullLogger<EmbeddingDimensionCheck>.Instance);

        await Should.NotThrowAsync(() => check.StartAsync(CancellationToken.None));
    }

    [Fact]
    public async Task Fails_start_up_when_dimensions_differ()
    {
        var check = new EmbeddingDimensionCheck(
            new FixedDimensionClient(768),
            Options.Create(new ModelsOptions()),
            Options.Create(new ChunkingOptions()),
            NullLogger<EmbeddingDimensionCheck>.Instance);

        var ex = await Should.ThrowAsync<InvalidOperationException>(() => check.StartAsync(CancellationToken.None));
        ex.Message.ShouldContain("768");
        ex.Message.ShouldContain("1024");
    }

    [Fact]
    public async Task Fails_start_up_when_chunks_can_exceed_the_model_input_window()
    {
        var check = new EmbeddingDimensionCheck(
            new FixedDimensionClient(1024, maxInputLength: 512),
            Options.Create(new ModelsOptions()),
            Options.Create(new ChunkingOptions { MaxTokens = 1000 }),
            NullLogger<EmbeddingDimensionCheck>.Instance);

        var ex = await Should.ThrowAsync<InvalidOperationException>(() => check.StartAsync(CancellationToken.None));
        ex.Message.ShouldContain("Chunking:MaxTokens is 1000");
        ex.Message.ShouldContain("512");
    }

    [Fact]
    public async Task Accepts_a_window_at_least_as_long_as_the_largest_chunk_and_a_server_that_does_not_report_one()
    {
        await Should.NotThrowAsync(() => new EmbeddingDimensionCheck(
            new FixedDimensionClient(1024, maxInputLength: 1000),
            Options.Create(new ModelsOptions()),
            Options.Create(new ChunkingOptions { MaxTokens = 1000 }),
            NullLogger<EmbeddingDimensionCheck>.Instance).StartAsync(CancellationToken.None));

        await Should.NotThrowAsync(() => new EmbeddingDimensionCheck(
            new FixedDimensionClient(1024, maxInputLength: null),
            Options.Create(new ModelsOptions()),
            Options.Create(new ChunkingOptions { MaxTokens = 8000 }),
            NullLogger<EmbeddingDimensionCheck>.Instance).StartAsync(CancellationToken.None));
    }

    private sealed class FixedDimensionClient(int dimensions, int? maxInputLength = null) : IEmbeddingClient, IEmbeddingModelInfo
    {
        public Task<IReadOnlyList<ReadOnlyMemory<float>>> EmbedAsync(IReadOnlyList<string> texts, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<ReadOnlyMemory<float>>>(texts.Select(_ => new ReadOnlyMemory<float>(new float[dimensions])).ToList());

        public Task<int?> GetMaxInputLengthAsync(CancellationToken cancellationToken) => Task.FromResult(maxInputLength);
    }
}
