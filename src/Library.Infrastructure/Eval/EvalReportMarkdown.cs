using System.Globalization;
using System.Text;
using Library.Core.Eval;

namespace Library.Infrastructure.Eval;

/// <summary>The audit artifact: every query with its top hits grouped by book, so a human can judge misses in minutes after a batch lands.</summary>
public static class EvalReportMarkdown
{
    public static string SummaryTable(EvalReport report)
    {
        ArgumentNullException.ThrowIfNull(report);
        var sb = new StringBuilder();
        sb.Append(CultureInfo.InvariantCulture, $"{"mode",-24} {"hit@3",7} {"MRR",6} {"book@3",7} {"ch@3/book",9} {"p50 ms",7} {"p95 ms",7}\n");
        foreach (var s in report.Summaries.Concat(report.BySource))
        {
            sb.Append(CultureInfo.InvariantCulture, $"{s.Mode,-24} {s.HitAt3,3}/{s.Queries,-3} {s.Mrr,6:F3} {s.BookInTop3,3}/{s.Queries,-3} {s.ChapterInTop3WithinBook,5}/{s.Queries,-3} {s.P50Ms,7:F0} {s.P95Ms,7:F0}\n");
        }

        return sb.ToString();
    }

    public static string Render(EvalReport report, bool allModes)
    {
        ArgumentNullException.ThrowIfNull(report);
        var sb = new StringBuilder();
        sb.Append(CultureInfo.InvariantCulture, $"# Retrieval evaluation — {report.GeneratedAt:yyyy-MM-dd HH:mm} UTC\n\n");
        sb.Append(CultureInfo.InvariantCulture, $"Shelf: {report.Books} books, {report.Chunks:N0} chunks, embedding model `{report.EmbedModel}`. Queries: {report.Queries.Count}, top {report.TopK} hits per mode.\n\n");

        sb.Append("## Summary\n\n| mode | hit@3 | MRR | book in top 3 | chapter in top 3 within book | p50 ms | p95 ms |\n|---|---|---|---|---|---|---|\n");
        foreach (var s in report.Summaries.Concat(report.BySource))
        {
            sb.Append(CultureInfo.InvariantCulture, $"| {s.Mode} | {s.HitAt3}/{s.Queries} ({s.HitAt3Rate:P0}) | {s.Mrr:F3} | {s.BookInTop3}/{s.Queries} | {s.ChapterInTop3WithinBook}/{s.Queries} | {s.P50Ms:F0} | {s.P95Ms:F0} |\n");
        }

        sb.Append(CultureInfo.InvariantCulture, $"\n## Gate\n\n**{(report.Gate.Passed ? "PASS" : "FAIL")}**\n\n");
        foreach (var check in report.Gate.Checks)
        {
            sb.Append(CultureInfo.InvariantCulture, $"- {check}\n");
        }

        var misses = report.RunsFor(report.ProductionMode).Where(r => r.Outcome.Rank is null or > 3).ToList();
        sb.Append(CultureInfo.InvariantCulture, $"\n## Misses in {report.ProductionMode}\n\n");
        if (misses.Count == 0)
        {
            sb.Append("None.\n");
        }
        else
        {
            sb.Append("| id | query | rank | book rank | accept | top hit |\n|---|---|---|---|---|---|\n");
            foreach (var m in misses)
            {
                var top = m.Hits.Count == 0 ? "—" : $"{m.Hits[0].Book} ch {m.Hits[0].Chapter}";
                sb.Append(CultureInfo.InvariantCulture, $"| {m.Query.Id} | {Escape(m.Query.Query)} | {RankText(m.Outcome.Rank)} | {RankText(m.Outcome.BookRank)} | {AcceptText(m.Query)} | {top} |\n");
            }

            var known = misses.Where(m => m.Query.Note is not null).ToList();
            if (known.Count > 0)
            {
                sb.Append("\nKnown misses, audited:\n\n");
                foreach (var m in known)
                {
                    sb.Append(CultureInfo.InvariantCulture, $"- **{m.Query.Id}** — {Escape(m.Query.Note!)}\n");
                }
            }
        }

        sb.Append("\n## Queries\n");
        foreach (var query in report.Queries)
        {
            sb.Append(CultureInfo.InvariantCulture, $"\n### {query.Id} — {Escape(query.Query)}\n\n");
            sb.Append(CultureInfo.InvariantCulture, $"source: {query.Source} · tags: {(query.Tags.Count == 0 ? "—" : string.Join(", ", query.Tags))} · books: {(query.Books is null ? "all" : string.Join(", ", query.Books))} · accept: {AcceptText(query)}\n\n");
            if (query.Note is not null)
            {
                sb.Append(CultureInfo.InvariantCulture, $"note: {Escape(query.Note)}\n\n");
            }
            sb.Append("| mode | rank | book rank | chapter rank in book | ms |\n|---|---|---|---|---|\n");
            foreach (var run in report.Runs.Where(r => r.Query.Id == query.Id))
            {
                sb.Append(CultureInfo.InvariantCulture, $"| {run.Mode} | {RankText(run.Outcome.Rank)} | {RankText(run.Outcome.BookRank)} | {RankText(run.Outcome.ChapterRankInBook)} | {run.Outcome.LatencyMs:F0} |\n");
            }

            foreach (var run in report.Runs.Where(r => r.Query.Id == query.Id && (allModes || r.Mode == report.ProductionMode)))
            {
                sb.Append(CultureInfo.InvariantCulture, $"\n{run.Mode}, top {report.TopK} grouped by book:\n\n");
                if (run.Hits.Count == 0)
                {
                    sb.Append("- no hits\n");
                    continue;
                }

                foreach (var group in run.Hits.Select((h, i) => (Hit: h, Position: i + 1)).GroupBy(x => x.Hit.Book, StringComparer.OrdinalIgnoreCase))
                {
                    var parts = group.Select(x =>
                        $"#{x.Position} ch {x.Hit.Chapter} › {Escape(x.Hit.HeadingPath)} ({x.Hit.Score.ToString("F3", CultureInfo.InvariantCulture)}{(query.Accepts(x.Hit.Book, x.Hit.Chapter) ? " ✓" : "")})");
                    sb.Append(CultureInfo.InvariantCulture, $"- **{group.Key}**: {string.Join("; ", parts)}\n");
                }
            }
        }

        return sb.ToString();
    }

    private static string RankText(int? rank) => rank is { } r ? r.ToString(CultureInfo.InvariantCulture) : "—";

    private static string AcceptText(EvalQuery query) =>
        query.Accept.Count == 0
            ? "any chapter"
            : string.Join(", ", query.Accept.GroupBy(a => a.Book, StringComparer.OrdinalIgnoreCase).Select(g => $"{g.Key} ch {string.Join('/', g.Select(a => a.Chapter))}"));

    private static string Escape(string text) => text.Replace("|", "\\|", StringComparison.Ordinal).ReplaceLineEndings(" ");
}
