using Library.Core.Abstractions;
using Library.Infrastructure.Configuration;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Library.Infrastructure.Models;

/// <summary>Fails start-up when the served model's dimension differs from the schema's; a silent mismatch would corrupt every search.</summary>
internal sealed partial class EmbeddingDimensionCheck(
    IEmbeddingClient embeddings,
    IOptions<ModelsOptions> options,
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
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    private static partial class Log
    {
        [LoggerMessage(Level = LogLevel.Information, Message = "Embedding model {Model} serves {Dimensions} dimensions")]
        public static partial void DimensionsVerified(ILogger logger, string model, int dimensions);
    }
}
