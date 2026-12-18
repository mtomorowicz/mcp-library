using Library.Core.Abstractions;
using Library.Core.Model;
using Library.Infrastructure.Configuration;
using Library.Infrastructure.Conversion;
using Library.Infrastructure.Indexing;
using Microsoft.Extensions.Options;

namespace Library.Infrastructure.Pipeline;

/// <param name="Files">Names in <c>raw/</c>; null takes every file there and every converted book.</param>
/// <param name="Overrides">Only with a single file.</param>
public sealed record IngestRequest(IReadOnlyList<string>? Files = null, BookOverrides? Overrides = null, bool Force = false);

/// <summary>Follows a run. <see cref="Progressed"/> comes from several threads, the others in order, one per stage.</summary>
public interface IIngestObserver
{
    void Progressed(IngestProgress progress)
    {
    }

    void Converted(IReadOnlyList<ConversionReport> reports)
    {
    }

    void Indexed(IReadOnlyList<IndexReport> reports)
    {
    }

    /// <param name="reports">Null when no summary model is configured.</param>
    void Summarised(IReadOnlyList<IndexGenerationReport>? reports)
    {
    }
}

/// <summary>A service the run depends on stopped answering. The report says how far each book came.</summary>
public sealed class IngestStoppedException(string stage, string reason, IngestReport report, Exception inner) : Exception(reason, inner)
{
    public string Stage { get; } = stage;

    public IngestReport Report { get; } = report;
}

/// <summary>
/// convert, index and generate-index in one run, for the <c>add</c> command and the worker. A book that fails does not stop
/// the others; a service that stops answering ends the run, because every further book would fail with it.
/// </summary>
public sealed class IngestPipeline(
    LibraryConverter converter,
    BookIndexer indexer,
    IndexGenerator generator,
    IEmbeddingClient embeddings,
    IOptions<LibraryOptions> library,
    IOptions<SummaryOptions> summaries)
{
    /// <summary>The embedding server is needed only after a conversion that can take hours, so it is tried first.</summary>
    public async Task ProbeAsync(CancellationToken cancellationToken)
    {
        try
        {
            await embeddings.EmbedAsync(["availability probe"], cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ServiceOutage.Describe(ex, cancellationToken) is not null)
        {
            throw new IngestStoppedException("start", ServiceOutage.Describe(ex, cancellationToken)!, new IngestReport([]), ex);
        }
    }

    public async Task<IngestReport> RunAsync(IngestRequest request, IIngestObserver observer, CancellationToken cancellationToken)
    {
        var raw = Path.Combine(library.Value.DataRoot, "raw");
        Directory.CreateDirectory(raw);
        var sources = request.Files?.Select(f => Path.Combine(raw, f)).ToList() ?? LibraryConverter.SourcesIn(raw);
        var tracker = new IngestTracker(sources, observer.Progressed);
        var stage = "convert";
        try
        {
            observer.Converted(await converter.ConvertAsync(sources, Path.Combine(library.Value.DataRoot, "md"), request.Force, dryRun: false, request.Overrides, tracker.Convert, cancellationToken).ConfigureAwait(false));

            stage = "index";
            var slugs = request.Files is null ? null : tracker.ConvertedSlugs();
            observer.Indexed(await indexer.IndexAsync(slugs, force: false, tracker.Index, cancellationToken).ConfigureAwait(false));

            stage = "generate-index";
            observer.Summarised(summaries.Value.IsConfigured
                ? await generator.GenerateAsync(slugs, force: false, tracker.Summarise, cancellationToken).ConfigureAwait(false)
                : null);
            return tracker.ToReport();
        }
        catch (Exception ex) when (ServiceOutage.Describe(ex, cancellationToken) is not null)
        {
            var reason = ServiceOutage.Describe(ex, cancellationToken)!;
            throw new IngestStoppedException(stage, reason, tracker.ToReport($"Stopped at {stage}: {reason}"), ex);
        }
    }
}
