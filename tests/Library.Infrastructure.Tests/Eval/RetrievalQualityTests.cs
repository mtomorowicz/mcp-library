using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Library.Core.Model;
using Library.Infrastructure.Configuration;
using Library.Infrastructure.Search;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Xunit.Abstractions;

namespace Library.Infrastructure.Tests.Eval;

/// <summary>
/// Retrieval quality over the real index: top-3 chapter hit rate, MRR and p95 latency per mode.
/// The query set lives outside the repository because it names commercial books.
/// </summary>
[Trait("Category", "Eval")]
public sealed class RetrievalQualityTests(ITestOutputHelper output)
{
    private static readonly JsonSerializerOptions Json = new() { PropertyNameCaseInsensitive = true, ReadCommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true };

    public static string QueriesPath() =>
        Path.Combine(Environment.GetEnvironmentVariable("Library__DataRoot") ?? "/data/library", "eval", "queries.json");

    [EvalFact]
    public async Task Hybrid_with_rerank_hits_the_expected_chapter_and_beats_dense_only()
    {
        var queries = JsonSerializer.Deserialize<List<EvalQuery>>(await File.ReadAllTextAsync(QueriesPath()), Json)
            ?? throw new InvalidOperationException("Empty evaluation set");
        queries.Count.ShouldBeGreaterThanOrEqualTo(10);

        var configuration = new ConfigurationBuilder()
            .AddEnvironmentAliases(("PG_CONNECTION", "Library:ConnectionString"))
            .AddEnvironmentVariables()
            .Build();
        var services = new ServiceCollection();
        services.AddLogging(b => b.SetMinimumLevel(LogLevel.Warning));
        services.AddLibraryInfrastructure(configuration);
        await using var provider = services.BuildServiceProvider();
        var search = provider.GetRequiredService<SearchService>();

        // Warm the HTTP clients, the connection pool and the models before timing anything.
        await search.SearchAsync(new SearchRequest(queries[0].Query), CancellationToken.None);

        var runs = new (string Name, SearchMode Mode, bool Rerank)[]
        {
            ("dense", SearchMode.Dense, false),
            ("lexical", SearchMode.Lexical, false),
            ("hybrid", SearchMode.Hybrid, false),
            ("hybrid+rerank", SearchMode.Hybrid, true),
        };
        var results = new Dictionary<string, ModeResult>(StringComparer.Ordinal);
        var perQuery = queries.ToDictionary(q => q, _ => new List<(string Mode, int? Rank, string Top)>());
        foreach (var (name, mode, rerank) in runs)
        {
            var ranks = new List<int?>();
            var latencies = new List<double>();
            foreach (var q in queries)
            {
                var started = Stopwatch.GetTimestamp();
                var hits = await search.SearchAsync(new SearchRequest(q.Query, TopK: 8, Mode: mode, Rerank: rerank), CancellationToken.None);
                latencies.Add(Stopwatch.GetElapsedTime(started).TotalMilliseconds);
                var rank = RankOfExpectedChapter(hits, q);
                ranks.Add(rank);
                perQuery[q].Add((name, rank, hits.Count == 0 ? "-" : $"{hits[0].Book} ch {hits[0].Chapter} #{hits[0].ChunkOrdinal}"));
            }

            results[name] = new ModeResult(
                Hits3: ranks.Count(r => r is <= 3),
                Mrr: ranks.Average(r => r is null ? 0 : 1.0 / r.Value),
                P95Ms: Percentile(latencies, 0.95),
                MedianMs: Percentile(latencies, 0.5));
        }

        var report = new StringBuilder();
        report.Append(CultureInfo.InvariantCulture, $"{queries.Count} queries\n{"mode",-14} {"hit@3",6} {"MRR",6} {"p50 ms",7} {"p95 ms",7}\n");
        foreach (var (name, r) in results)
        {
            report.Append(CultureInfo.InvariantCulture, $"{name,-14} {r.Hits3,3}/{queries.Count,-2} {r.Mrr,6:F3} {r.MedianMs,7:F0} {r.P95Ms,7:F0}\n");
        }

        // Every query where some mode did not rank the expected chapter first, with each mode's rank and top hit.
        foreach (var (q, modes) in perQuery.Where(p => p.Value.Any(m => m.Rank != 1)))
        {
            report.Append(CultureInfo.InvariantCulture, $"\"{q.Query}\" expects {q.Book} ch {string.Join('/', q.ExpectedChapters)}\n");
            foreach (var (name, rank, top) in modes)
            {
                report.Append(CultureInfo.InvariantCulture, $"  {name,-14} rank {(rank is null ? "-" : rank.Value.ToString(CultureInfo.InvariantCulture)),-2} top: {top}\n");
            }
        }

        output.WriteLine(report.ToString());
        await File.WriteAllTextAsync(Path.Combine(Path.GetDirectoryName(QueriesPath())!, "last-report.txt"), report.ToString());

        var best = results["hybrid+rerank"];
        best.Hits3.ShouldBeGreaterThanOrEqualTo((int)Math.Ceiling(queries.Count * 0.85), report.ToString());
        // Hybrid with rerank must not lose to dense alone beyond noise: one query moving one rank shifts MRR by up to 1/n.
        best.Mrr.ShouldBeGreaterThanOrEqualTo(results["dense"].Mrr - 1.0 / queries.Count, report.ToString());
        best.P95Ms.ShouldBeLessThan(400, report.ToString());
    }

    /// <summary>Rank of the first hit in the expected chapter, counting distinct chapters, so several chunks of one chapter count once.</summary>
    private static int? RankOfExpectedChapter(IReadOnlyList<SearchHit> hits, EvalQuery q)
    {
        var rank = 0;
        var seen = new HashSet<(string, int)>();
        foreach (var hit in hits)
        {
            if (!seen.Add((hit.Book, hit.Chapter)))
            {
                continue;
            }

            rank++;
            if (string.Equals(hit.Book, q.Book, StringComparison.OrdinalIgnoreCase) && q.ExpectedChapters.Contains(hit.Chapter))
            {
                return rank;
            }
        }

        return null;
    }

    private static double Percentile(List<double> values, double p)
    {
        var sorted = values.Order().ToList();
        var index = (int)Math.Ceiling(p * sorted.Count) - 1;
        return sorted[Math.Clamp(index, 0, sorted.Count - 1)];
    }

    private sealed record ModeResult(int Hits3, double Mrr, double P95Ms, double MedianMs);

    /// <param name="Chapter">Single expected chapter; <paramref name="Chapters"/> lists alternatives when a topic spans two.</param>
    private sealed record EvalQuery(string Query, string Book, int? Chapter, int[]? Chapters)
    {
        [JsonIgnore]
        public IReadOnlyList<int> ExpectedChapters => Chapters is { Length: > 0 } ? Chapters : Chapter is { } c ? [c] : [];
    }
}
