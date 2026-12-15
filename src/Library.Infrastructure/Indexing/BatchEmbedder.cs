using Library.Core.Abstractions;

namespace Library.Infrastructure.Indexing;

/// <summary>Embeds many texts in batches of 32 with two batches in flight: enough to keep the GPU busy without starving the reranker.</summary>
public sealed class BatchEmbedder(IEmbeddingClient client)
{
    public const int BatchSize = 32;
    public const int Concurrency = 2;

    public async Task<IReadOnlyList<ReadOnlyMemory<float>>> EmbedAsync(IReadOnlyList<string> texts, CancellationToken cancellationToken)
    {
        var result = new ReadOnlyMemory<float>[texts.Count];
        using var gate = new SemaphoreSlim(Concurrency);
        var tasks = new List<Task>();
        for (var start = 0; start < texts.Count; start += BatchSize)
        {
            var offset = start;
            var batch = texts.Skip(offset).Take(BatchSize).ToList();
            tasks.Add(Run(offset, batch));
        }

        await Task.WhenAll(tasks).ConfigureAwait(false);
        return result;

        async Task Run(int offset, List<string> batch)
        {
            await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                var vectors = await client.EmbedAsync(batch, cancellationToken).ConfigureAwait(false);
                if (vectors.Count != batch.Count)
                {
                    throw new InvalidOperationException($"Embedding server returned {vectors.Count} vectors for {batch.Count} texts");
                }

                for (var i = 0; i < vectors.Count; i++)
                {
                    result[offset + i] = vectors[i];
                }
            }
            finally
            {
                gate.Release();
            }
        }
    }
}
