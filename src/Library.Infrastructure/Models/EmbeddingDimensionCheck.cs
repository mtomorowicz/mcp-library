using Library.Core.Abstractions;
using Library.Core.Chunking;
using Library.Infrastructure.Configuration;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Library.Infrastructure.Models;

/// <summary>
/// Stops the host when the served model's dimension differs from the schema's, or when chunks can be longer than the model reads:
/// a silent mismatch would corrupt every search, and silent truncation would index only the start of each chunk.
/// An embedding server that does not answer is no such mismatch: the host starts, serves what needs no model, and
/// the check is made when the server is there.
/// </summary>
internal sealed partial class EmbeddingDimensionCheck(
    IEmbeddingClient embeddings,
    IOptions<ModelsOptions> options,
    IOptions<ChunkingOptions> chunking,
    IHostApplicationLifetime lifetime,
    TimeProvider time,
    ILogger<EmbeddingDimensionCheck> logger) : IHostedService, IDisposable
{
    private static readonly TimeSpan RetryEvery = TimeSpan.FromSeconds(15);

    private readonly CancellationTokenSource stopping = new();
    private Task waiting = Task.CompletedTask;
    private int stopped;

    // The first try goes through the client's retries and timeouts, so a server that accepts the connection and
    // does not answer holds start-up back for Models:TotalTimeoutSeconds.
    public async Task StartAsync(CancellationToken cancellationToken)
    {
        try
        {
            if (await MismatchAsync(cancellationToken).ConfigureAwait(false) is { } mismatch)
            {
                throw new InvalidOperationException(mismatch);
            }
        }
        catch (Exception ex) when (ServiceOutage.Identify(ex, cancellationToken) == ServiceOutage.ModelServer)
        {
            Log.Waiting(logger, options.Value.EmbedModel, ex.Message);
            waiting = WaitAsync(stopping.Token);
        }
    }

    public async Task StopAsync(CancellationToken cancellationToken)
    {
        if (Interlocked.Exchange(ref stopped, 1) == 0)
        {
            await stopping.CancelAsync().ConfigureAwait(false);
        }

        await waiting.WaitAsync(cancellationToken).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
    }

    // A host that is disposed without being stopped, or before it, must end the wait all the same.
    public void Dispose()
    {
        if (Interlocked.Exchange(ref stopped, 1) == 0)
        {
            stopping.Cancel();
        }

        stopping.Dispose();
    }

    private async Task WaitAsync(CancellationToken cancellationToken)
    {
        string? unexpected = null;
        while (!cancellationToken.IsCancellationRequested)
        {
            try
            {
                await Task.Delay(RetryEvery, time, cancellationToken).ConfigureAwait(false);
                if (await MismatchAsync(cancellationToken).ConfigureAwait(false) is { } mismatch)
                {
                    // The same end as at start-up, where the exception stops the host: a restart then fails with this message.
                    Log.Mismatch(logger, mismatch);
                    Environment.ExitCode = 1;
                    lifetime.StopApplication();
                }

                return;
            }
            catch (Exception) when (cancellationToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception ex) when (ServiceOutage.Identify(ex, cancellationToken) == ServiceOutage.ModelServer)
            {
                // Still away; the first failure was logged.
            }
#pragma warning disable CA1031 // an answer that is an error says nothing about the model: the host goes on serving and asks again
            catch (Exception ex)
#pragma warning restore CA1031
            {
                if (!string.Equals(unexpected, ex.Message, StringComparison.Ordinal))
                {
                    unexpected = ex.Message;
                    Log.StillWaiting(logger, ex, options.Value.EmbedModel);
                }
            }
        }
    }

    /// <summary>What does not fit between the served model and this library; null when they fit.</summary>
    private async Task<string?> MismatchAsync(CancellationToken cancellationToken)
    {
        var model = options.Value.EmbedModel;
        var expected = options.Value.EmbedDimensions;
        var vectors = await embeddings.EmbedAsync(["dimension probe"], cancellationToken).ConfigureAwait(false);
        var actual = vectors[0].Length;
        if (actual != expected)
        {
            return $"Embedding model {model} returns {actual} dimensions but the schema expects {expected}";
        }

        Log.DimensionsVerified(logger, model, actual);

        if (embeddings is IEmbeddingModelInfo info && await info.GetMaxInputLengthAsync(cancellationToken).ConfigureAwait(false) is { } maxInput)
        {
            if (chunking.Value.MaxTokens > maxInput)
            {
                return $"Chunking:MaxTokens is {chunking.Value.MaxTokens} but embedding model {model} reads at most {maxInput} tokens; lower MaxTokens or serve a model with a longer window";
            }

            Log.WindowVerified(logger, model, maxInput, chunking.Value.MaxTokens);
        }

        return null;
    }

    private static partial class Log
    {
        [LoggerMessage(Level = LogLevel.Information, Message = "Embedding model {Model} serves {Dimensions} dimensions")]
        public static partial void DimensionsVerified(ILogger logger, string model, int dimensions);

        [LoggerMessage(Level = LogLevel.Information, Message = "Embedding model {Model} reads {MaxInput} tokens; chunks are at most {MaxTokens}")]
        public static partial void WindowVerified(ILogger logger, string model, int maxInput, int maxTokens);

        [LoggerMessage(Level = LogLevel.Warning, Message = "The embedding server for {Model} does not answer ({Reason}); starting without it and checking the model when it does. Until then only lexical search, reading and related passages work")]
        public static partial void Waiting(ILogger logger, string model, string reason);

        [LoggerMessage(Level = LogLevel.Critical, Message = "The embedding server is back and does not fit this library, stopping: {Reason}")]
        public static partial void Mismatch(ILogger logger, string reason);

        [LoggerMessage(Level = LogLevel.Warning, Message = "The embedding server for {Model} answers with an error; the model is checked when it answers properly")]
        public static partial void StillWaiting(ILogger logger, Exception exception, string model);
    }
}
