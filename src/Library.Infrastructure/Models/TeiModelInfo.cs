namespace Library.Infrastructure.Models;

/// <summary>Optional capability of an embedding client: what the served model accepts. Fakes do not implement it, so the start-up check skips them.</summary>
internal interface IEmbeddingModelInfo
{
    /// <returns>The longest input the model takes, in tokens; null when the server does not say.</returns>
    Task<int?> GetMaxInputLengthAsync(CancellationToken cancellationToken);
}
