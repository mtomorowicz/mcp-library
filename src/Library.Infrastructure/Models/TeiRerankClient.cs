using System.Diagnostics;
using System.Net.Http.Json;
using System.Text.Json.Serialization;
using Library.Core.Abstractions;
using Library.Core.Model;
using Library.Infrastructure.Telemetry;

namespace Library.Infrastructure.Models;

/// <summary>Talks to text-embeddings-inference's <c>/rerank</c> endpoint (cross-encoder, bge-reranker-v2-m3).</summary>
internal sealed class TeiRerankClient(HttpClient http) : IRerankClient
{
    public async Task<IReadOnlyList<RerankScore>> RerankAsync(string query, IReadOnlyList<string> documents, CancellationToken cancellationToken)
    {
        if (documents.Count == 0)
        {
            return [];
        }

        // truncate: a chunk plus the query can exceed the reranker's window only for pathological chunks; cutting the tail beats a 413.
        var started = Stopwatch.GetTimestamp();
        using var response = await http.PostAsJsonAsync("rerank", new RerankRequest(query, documents, Truncate: true), cancellationToken).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();

        var body = await response.Content.ReadFromJsonAsync<List<RerankItem>>(cancellationToken).ConfigureAwait(false)
            ?? throw new InvalidOperationException("Empty response from the rerank server");
        LibraryMetrics.RerankDuration.Record(Stopwatch.GetElapsedTime(started).TotalMilliseconds, new KeyValuePair<string, object?>("documents", documents.Count));

        return body
            .OrderByDescending(item => item.Score)
            .ThenBy(item => item.Index)
            .Select(item => new RerankScore(item.Index, item.Score))
            .ToList();
    }

    private sealed record RerankRequest(
        [property: JsonPropertyName("query")] string Query,
        [property: JsonPropertyName("texts")] IReadOnlyList<string> Texts,
        [property: JsonPropertyName("truncate")] bool Truncate);

    private sealed record RerankItem(
        [property: JsonPropertyName("index")] int Index,
        [property: JsonPropertyName("score")] double Score);
}
