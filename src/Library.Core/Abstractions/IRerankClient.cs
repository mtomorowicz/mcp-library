using Library.Core.Model;

namespace Library.Core.Abstractions;

public interface IRerankClient
{
    /// <summary>Scores each document against the query; results are sorted by score descending.</summary>
    Task<IReadOnlyList<RerankScore>> RerankAsync(string query, IReadOnlyList<string> documents, CancellationToken cancellationToken);
}
