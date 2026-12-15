namespace Library.Core.Abstractions;

public interface IEmbeddingClient
{
    /// <summary>Embeds texts in order; vectors are L2-normalised so cosine distance equals inner product.</summary>
    Task<IReadOnlyList<ReadOnlyMemory<float>>> EmbedAsync(IReadOnlyList<string> texts, CancellationToken cancellationToken);
}
