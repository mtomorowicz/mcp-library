using Library.Core.Abstractions;
using Library.Core.Chunking;
using Library.Infrastructure.Configuration;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Library.Infrastructure.Models;

/// <summary>
/// Fails start-up when the served model's dimension differs from the schema's, or when chunks can be longer than the model reads:
/// a silent mismatch would corrupt every search, and silent truncation would index only the start of each chunk.
/// </summary>
internal sealed partial class EmbeddingDimensionCheck(
    IEmbeddingClient embeddings,
    IOptions<ModelsOptions> options,
    IOptions<ChunkingOptions> chunking,
    ILogger<EmbeddingDimensionCheck> logger) : IHostedService
{
    public async Task StartAsync(CancellationToken cancellationToken)
    {
        var model = options.Value.EmbedModel;
        var expected = options.Value.EmbedDimensions;
        var vectors = await embeddings.EmbedAsync(["dimension probe"], cancellationToken).ConfigureAwait(false);
        var actual = vectors[0].Length;
        if (actual != expected)
        {
            throw new InvalidOperationException(
                $"Embedding model {model} returns {actual} dimensions but the schema expects {expected}");
        }

        Log.DimensionsVerified(logger, model, actual);

        if (embeddings is IEmbeddingModelInfo info && await info.GetMaxInputLengthAsync(cancellationToken).ConfigureAwait(false) is { } maxInput)
        {
            if (chunking.Value.MaxTokens > maxInput)
            {
                throw new InvalidOperationException(
                    $"Chunking:MaxTokens is {chunking.Value.MaxTokens} but embedding model {model} reads at most {maxInput} tokens; lower MaxTokens or serve a model with a longer window");
            }

            Log.WindowVerified(logger, model, maxInput, chunking.Value.MaxTokens);
        }
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    private static partial class Log
    {
        [LoggerMessage(Level = LogLevel.Information, Message = "Embedding model {Model} serves {Dimensions} dimensions")]
        public static partial void DimensionsVerified(ILogger logger, string model, int dimensions);

        [LoggerMessage(Level = LogLevel.Information, Message = "Embedding model {Model} reads {MaxInput} tokens; chunks are at most {MaxTokens}")]
        public static partial void WindowVerified(ILogger logger, string model, int maxInput, int maxTokens);
    }
}
