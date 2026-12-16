using System.Net.Http.Json;
using System.Text.Json.Serialization;
using Library.Core.Abstractions;
using Library.Infrastructure.Configuration;
using Microsoft.Extensions.Options;

namespace Library.Infrastructure.Models;

/// <summary>Talks to text-embeddings-inference through its OpenAI-compatible <c>/v1/embeddings</c> endpoint.</summary>
internal sealed class TeiEmbeddingClient(HttpClient http, IOptions<ModelsOptions> options) : IEmbeddingClient, IEmbeddingModelInfo
{
    public async Task<int?> GetMaxInputLengthAsync(CancellationToken cancellationToken)
    {
        var info = await http.GetFromJsonAsync<InfoResponse>("info", cancellationToken).ConfigureAwait(false);
        return info?.MaxInputLength;
    }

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
            result[item.Index] = Normalised(item.Embedding);
        }

        return result;
    }

    /// <summary>TEI normalises bge-m3 output by default; this guards a server started without it.</summary>
    private static float[] Normalised(float[] vector)
    {
        double sum = 0;
        foreach (var v in vector)
        {
            sum += (double)v * v;
        }

        var norm = Math.Sqrt(sum);
        if (norm == 0 || Math.Abs(norm - 1) < 1e-3)
        {
            return vector;
        }

        for (var i = 0; i < vector.Length; i++)
        {
            vector[i] = (float)(vector[i] / norm);
        }

        return vector;
    }

    private sealed record InfoResponse([property: JsonPropertyName("max_input_length")] int? MaxInputLength);

    private sealed record EmbeddingsRequest(
        [property: JsonPropertyName("input")] IReadOnlyList<string> Input,
        [property: JsonPropertyName("model")] string Model);

    private sealed record EmbeddingsResponse([property: JsonPropertyName("data")] IReadOnlyList<EmbeddingItem> Data);

    private sealed record EmbeddingItem(
        [property: JsonPropertyName("index")] int Index,
        [property: JsonPropertyName("embedding")] float[] Embedding);
}
