using System.Net.Http.Json;
using System.Text.Json.Serialization;
using Library.Core.Abstractions;
using Library.Infrastructure.Configuration;
using Microsoft.Extensions.Options;

namespace Library.Infrastructure.Models;

/// <summary>Talks to text-embeddings-inference through its OpenAI-compatible <c>/v1/embeddings</c> endpoint.</summary>
internal sealed class TeiEmbeddingClient(HttpClient http, IOptions<ModelsOptions> options) : IEmbeddingClient
{
    public async Task<IReadOnlyList<ReadOnlyMemory<float>>> EmbedAsync(IReadOnlyList<string> texts, CancellationToken cancellationToken)
    {
        if (texts.Count == 0)
        {
            return [];
        }

        using var response = await http.PostAsJsonAsync(
            "v1/embeddings",
            new EmbeddingsRequest(texts, options.Value.EmbedModel),
            cancellationToken).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();

        var body = await response.Content.ReadFromJsonAsync<EmbeddingsResponse>(cancellationToken).ConfigureAwait(false)
            ?? throw new InvalidOperationException("Empty response from the embedding server");

        // TEI returns items in request order, but the index field is authoritative.
        var result = new ReadOnlyMemory<float>[texts.Count];
        foreach (var item in body.Data)
        {
            result[item.Index] = item.Embedding;
        }

        return result;
    }

    private sealed record EmbeddingsRequest(
        [property: JsonPropertyName("input")] IReadOnlyList<string> Input,
        [property: JsonPropertyName("model")] string Model);

    private sealed record EmbeddingsResponse([property: JsonPropertyName("data")] IReadOnlyList<EmbeddingItem> Data);

    private sealed record EmbeddingItem(
        [property: JsonPropertyName("index")] int Index,
        [property: JsonPropertyName("embedding")] float[] Embedding);
}
