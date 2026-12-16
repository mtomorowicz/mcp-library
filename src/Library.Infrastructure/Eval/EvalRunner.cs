using System.Diagnostics;
using Library.Core.Abstractions;
using Library.Core.Eval;
using Library.Core.Model;
using Library.Infrastructure.Configuration;
using Library.Infrastructure.Search;
using Microsoft.Extensions.Options;

namespace Library.Infrastructure.Eval;

public sealed record EvalMode(string Name, SearchMode Mode, bool Rerank, double? LexicalWeight = null);

public sealed record QueryRun(EvalQuery Query, string Mode, IReadOnlyList<SearchHit> Hits, QueryOutcome Outcome);

public sealed record EvalReport(
    DateTimeOffset GeneratedAt,
    int Books,
    int Chunks,
    string EmbedModel,
    int TopK,
    string ProductionMode,
    IReadOnlyList<EvalQuery> Queries,
    IReadOnlyList<ModeSummary> Summaries,
    IReadOnlyList<QueryRun> Runs,
    GateResult Gate,
    IReadOnlyList<ModeSummary> BySource)
{
    public ModeSummary Production => Summaries.Single(s => s.Mode == ProductionMode);

    public IEnumerable<QueryRun> RunsFor(string mode) => Runs.Where(r => r.Mode == mode);
}

/// <summary>Runs every query through every mode against the live index; the gate is judged on <see cref="ProductionMode"/> alone.</summary>
public sealed class EvalRunner(SearchService search, ILibraryStore store, IOptions<ModelsOptions> models, TimeProvider clock)
{
    public const string ProductionMode = "hybrid+rerank";

    public static readonly IReadOnlyList<EvalMode> StandardModes =
    [
        new("dense", SearchMode.Dense, false),
        new("lexical", SearchMode.Lexical, false),
        new("hybrid", SearchMode.Hybrid, false),
        new(ProductionMode, SearchMode.Hybrid, true),
    ];

    /// <summary>Fusion ablations beside the standard modes: dense candidates straight to the reranker, and a down-weighted lexical list.</summary>
    public static readonly IReadOnlyList<EvalMode> AblationModes =
    [
        .. StandardModes,
        new("dense+rerank", SearchMode.Dense, true),
        new("hybrid+rerank lex=0.5", SearchMode.Hybrid, true, 0.5),
        new("hybrid+rerank lex=0.25", SearchMode.Hybrid, true, 0.25),
        new("hybrid lex=0.5", SearchMode.Hybrid, false, 0.5),
    ];

    public async Task<EvalReport> RunAsync(IReadOnlyList<EvalQuery> queries, IReadOnlyList<EvalMode> modes, int topK, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(queries);
        ArgumentNullException.ThrowIfNull(modes);
        ArgumentOutOfRangeException.ThrowIfLessThan(queries.Count, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(topK, 3);
        if (modes.All(m => m.Name != ProductionMode))
        {
            throw new ArgumentException($"Modes must include {ProductionMode}, the one the gate is judged on", nameof(modes));
        }

        var status = await store.GetIndexStatusAsync(cancellationToken).ConfigureAwait(false);
        if (status.Count == 0)
        {
            throw new InvalidOperationException("Nothing is indexed; convert and index books before evaluating");
        }

        // Warm the HTTP clients, the connection pool and the models before timing anything.
        await search.SearchAsync(new SearchRequest(queries[0].Query, TopK: topK, Books: queries[0].Books), cancellationToken).ConfigureAwait(false);

        var runs = new List<QueryRun>(queries.Count * modes.Count);
        var summaries = new List<ModeSummary>(modes.Count);
        foreach (var mode in modes)
        {
            var outcomes = new List<QueryOutcome>(queries.Count);
            foreach (var query in queries)
            {
                var started = Stopwatch.GetTimestamp();
                var hits = await search.SearchAsync(new SearchRequest(query.Query, topK, query.Books, mode.Mode, mode.Rerank, mode.LexicalWeight), cancellationToken).ConfigureAwait(false);
                var outcome = EvalScoring.Score(query, hits, Stopwatch.GetElapsedTime(started).TotalMilliseconds);
                outcomes.Add(outcome);
                runs.Add(new QueryRun(query, mode.Name, hits, outcome));
            }

            summaries.Add(EvalScoring.Summarise(mode.Name, outcomes));
        }

        var production = summaries.Single(s => s.Mode == ProductionMode);
        // One extra row per query source, so hand-written and usage-drafted queries can be read apart; omitted when there is only one source.
        var sources = queries.Select(q => q.Source).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList();
        var bySource = sources.Count < 2
            ? []
            : sources.Select(source => EvalScoring.Summarise(
                $"{ProductionMode} [{source}]",
                runs.Where(r => r.Mode == ProductionMode && r.Query.Source == source).Select(r => r.Outcome).ToList())).ToList();
        return new EvalReport(
            clock.GetUtcNow(),
            status.Count,
            status.Sum(s => s.Chunks),
            models.Value.EmbedModel,
            topK,
            ProductionMode,
            queries,
            summaries,
            runs,
            EvalGate.Check(production),
            bySource);
    }
}
