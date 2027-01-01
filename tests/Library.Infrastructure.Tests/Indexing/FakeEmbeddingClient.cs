using System.Security.Cryptography;
using System.Text;
using Library.Core.Abstractions;

namespace Library.Infrastructure.Tests.Indexing;

/// <summary>Deterministic unit vectors seeded by the text, so the same text always gets the same embedding and tests need no GPU.</summary>
public sealed class FakeEmbeddingClient : IEmbeddingClient
{
    public const int Dimensions = 1024;

    public int Calls { get; private set; }

    public int TextsEmbedded { get; private set; }

    public int LargestRequest { get; private set; }

    /// <summary>A text containing this makes the request fail, as a model server that went away half-way through a book.</summary>
    public string? FailOn { get; set; }

    public Task<IReadOnlyList<ReadOnlyMemory<float>>> EmbedAsync(IReadOnlyList<string> texts, CancellationToken cancellationToken)
    {
        if (FailOn is { } marker && texts.Any(t => t.Contains(marker, StringComparison.Ordinal)))
        {
            throw new HttpRequestException("the embedding server is not there");
        }

        lock (this)
        {
            Calls++;
            TextsEmbedded += texts.Count;
            LargestRequest = Math.Max(LargestRequest, texts.Count);
        }

        return Task.FromResult<IReadOnlyList<ReadOnlyMemory<float>>>(texts.Select(Embed).ToList());
    }

    public static ReadOnlyMemory<float> Embed(string text)
    {
        var seed = BitConverter.ToInt32(SHA256.HashData(Encoding.UTF8.GetBytes(text)), 0);
        var random = new Random(seed);
        var vector = new float[Dimensions];
        double norm = 0;
        for (var i = 0; i < vector.Length; i++)
        {
            vector[i] = (float)(random.NextDouble() * 2 - 1);
            norm += (double)vector[i] * vector[i];
        }

        var scale = (float)(1 / Math.Sqrt(norm));
        for (var i = 0; i < vector.Length; i++)
        {
            vector[i] *= scale;
        }

        return vector;
    }
}
