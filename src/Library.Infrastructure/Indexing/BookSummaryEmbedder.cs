using Library.Core.Abstractions;
using Library.Core.Model;
using Library.Infrastructure.Configuration;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Library.Infrastructure.Indexing;

/// <summary>
/// Keeps <c>book.summary_embedding</c> in step with the current embedding model. The generator writes the vector with the
/// summary; after a model switch, <c>reindex --reason model</c> calls <see cref="ReembedAsync"/> so book routing uses the same space as the chunks.
/// </summary>
public sealed partial class BookSummaryEmbedder(ILibraryStore store, IEmbeddingClient embeddings, IOptions<ModelsOptions> models, ILogger<BookSummaryEmbedder> logger)
{
    public string EmbedModel => models.Value.EmbedModel;

    /// <summary>The text the vector represents: the title anchors the summary, as a user's question usually names the subject, not the book.</summary>
    public static string EmbeddingText(string title, string summary) => title + ". " + summary;

    public async Task StoreAsync(Book book, string summary, IReadOnlyList<string> tags, CancellationToken cancellationToken)
    {
        var vector = (await embeddings.EmbedAsync([EmbeddingText(book.Title, summary)], cancellationToken).ConfigureAwait(false))[0];
        await store.SetBookSummaryAsync(book.Id, summary, tags, vector, EmbedModel, cancellationToken).ConfigureAwait(false);
    }

    /// <returns>How many books were re-embedded.</returns>
    public async Task<int> ReembedAsync(CancellationToken cancellationToken)
    {
        var stale = (await store.ListBooksAsync(null, null, cancellationToken).ConfigureAwait(false))
            .Where(b => b.Summary is not null && !string.Equals(b.SummaryEmbedModel, EmbedModel, StringComparison.Ordinal))
            .ToList();
        if (stale.Count == 0)
        {
            return 0;
        }

        // In batches: the embedding server refuses a request with more texts than its client batch limit (64 as deployed).
        var vectors = await new BatchEmbedder(embeddings).EmbedAsync(stale.Select(b => EmbeddingText(b.Title, b.Summary!)).ToList(), cancellationToken).ConfigureAwait(false);
        for (var i = 0; i < stale.Count; i++)
        {
            await store.SetBookSummaryAsync(stale[i].Id, stale[i].Summary!, stale[i].Tags, vectors[i], EmbedModel, cancellationToken).ConfigureAwait(false);
        }

        Log.Reembedded(logger, stale.Count, EmbedModel);
        return stale.Count;
    }

    private static partial class Log
    {
        [LoggerMessage(Level = LogLevel.Information, Message = "{Count} book summaries re-embedded with {Model}")]
        public static partial void Reembedded(ILogger logger, int count, string model);
    }
}
