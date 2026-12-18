using System.CommandLine;
using System.Globalization;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.RegularExpressions;
using Library.Core.Abstractions;
using Library.Core.Eval;
using Library.Infrastructure.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace Library.Ingest.Commands;

internal static partial class UsageCommand
{
    public static readonly TimeSpan FollowUpWindow = TimeSpan.FromMinutes(10);

    private static readonly JsonSerializerOptions CandidateJson = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    public static Command Create(IServiceProvider services)
    {
        var since = new Option<DateTimeOffset?>("--since")
        {
            Description = "Start of the period (date or date-time, UTC unless an offset is given). Default: seven days ago.",
            CustomParser = result =>
            {
                var text = result.Tokens.Single().Value;
                if (DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var parsed))
                {
                    return parsed;
                }

                result.AddError($"'{text}' is not a date or date-time");
                return null;
            },
        };
        var candidates = new Option<bool>("--candidates") { Description = "Instead of the report: draft evaluation queries from the logged searches that are not in the query set yet, as JSON on stdout plus a Markdown audit table." };
        var audit = new Option<string?>("--audit") { Description = "Where --candidates writes the audit table; default <data root>/eval/candidates-<date>.md." };
        var includeUi = new Option<bool>("--include-ui") { Description = "Count the searches and reads of the web UI with those of the agents. Without it they are only named at the end." };
        var command = new Command("usage", "How the MCP tools were used: calls per tool per day and per protocol version, top queries, searches followed by a read, sessions without a call.")
        {
            since, candidates, audit, includeUi,
        };
        command.SetAction(async (parseResult, cancellationToken) =>
        {
            if (!DatabaseGate.TryRead(services))
            {
                return 2;
            }

            var from = parseResult.GetValue(since) ?? services.GetRequiredService<TimeProvider>().GetUtcNow().AddDays(-7);
            var log = services.GetRequiredService<IUsageLog>();
            if (parseResult.GetValue(candidates))
            {
                var dataRoot = services.GetRequiredService<IOptions<LibraryOptions>>().Value.DataRoot;
                var auditPath = parseResult.GetValue(audit)
                    ?? Path.Combine(dataRoot, "eval", "candidates-" + services.GetRequiredService<TimeProvider>().GetUtcNow().ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) + ".md");
                return await WriteCandidatesAsync(log, from, Path.Combine(dataRoot, "eval", "queries.json"), auditPath, parseResult.GetValue(includeUi), cancellationToken);
            }

            var report = await log.ReportAsync(from, FollowUpWindow, parseResult.GetValue(includeUi), cancellationToken);
            Console.WriteLine(string.Format(CultureInfo.InvariantCulture, "Usage since {0:yyyy-MM-dd HH:mm} UTC: {1} tool calls, {2} sessions", from.ToUniversalTime(), report.Calls, report.Sessions));
            var ui = string.Format(CultureInfo.InvariantCulture, "web UI: {0} searches, {1} chapters opened ({2})", report.Ui.Searches, report.Ui.Reads, parseResult.GetValue(includeUi) ? "counted above" : "not counted above");
            if (report.Calls == 0 && report.Sessions == 0)
            {
                Console.WriteLine(ui);
                return 0;
            }

            Console.WriteLine();
            Console.WriteLine($"{"day",-10}  {"tool",-16} {"calls",5}");
            foreach (var row in report.PerDay)
            {
                Console.WriteLine(string.Format(CultureInfo.InvariantCulture, "{0:yyyy-MM-dd}  {1,-16} {2,5}", row.Day, row.Tool, row.Calls));
            }

            if (report.PerProtocol.Count > 0)
            {
                Console.WriteLine();
                Console.WriteLine($"{"protocol version",-16} {"calls",5}");
                foreach (var row in report.PerProtocol)
                {
                    Console.WriteLine(string.Format(CultureInfo.InvariantCulture, "{0,-16} {1,5}", row.ProtocolVersion, row.Calls));
                }
            }

            if (report.TopQueries.Count > 0)
            {
                Console.WriteLine();
                Console.WriteLine($"{"calls",5}  {"last (UTC)",-16}  query");
                foreach (var q in report.TopQueries)
                {
                    Console.WriteLine(string.Format(CultureInfo.InvariantCulture, "{0,5}  {1:yyyy-MM-dd HH:mm}  {2}", q.Calls, q.LastAt.ToUniversalTime(), q.Query));
                }
            }

            Console.WriteLine();
            Console.WriteLine(string.Format(CultureInfo.InvariantCulture, "search_library followed by read_section within {0} min in the same session: {1}", FollowUpWindow.TotalMinutes, Share(report.SearchesFollowedByRead, report.Searches)));
            Console.WriteLine(string.Format(CultureInfo.InvariantCulture, "sessions with no library call: {0}", Share(report.SessionsWithoutCalls, report.Sessions)));
            Console.WriteLine(ui);
            return 0;
        });
        return command;
    }

    /// <summary>
    /// A draft entry per logged query the set does not hold yet. A read that followed the search prefills accept; without
    /// one, accept stays empty and the matched books go into the note, so the set stays invalid until a human has judged it.
    /// </summary>
    private static async Task<int> WriteCandidatesAsync(IUsageLog log, DateTimeOffset since, string queriesPath, string auditPath, bool includeUi, CancellationToken cancellationToken)
    {
        var known = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var nextId = 1;
        if (File.Exists(queriesPath))
        {
            try
            {
                var existing = EvalQuerySet.Parse(await File.ReadAllTextAsync(queriesPath, cancellationToken));
                known.UnionWith(existing.Select(q => Normalise(q.Query)));
                nextId = existing.Select(q => IdNumber().Match(q.Id)).Where(m => m.Success).Select(m => int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture)).DefaultIfEmpty(0).Max() + 1;
            }
            catch (FormatException ex)
            {
                Console.Error.WriteLine($"{queriesPath}: {ex.Message}; every logged query is a candidate");
            }
        }

        var all = await log.CandidatesAsync(since, FollowUpWindow, includeUi, cancellationToken);
        var fresh = all.Where(c => !known.Contains(Normalise(c.Query))).ToList();

        var entries = new List<CandidateEntry>();
        var table = new StringBuilder();
        table.Append(CultureInfo.InvariantCulture, $"# Evaluation candidates from usage since {since.ToUniversalTime():yyyy-MM-dd}\n\n");
        table.Append(CultureInfo.InvariantCulture, $"{all.Count} distinct queries logged, {fresh.Count} not in the query set. Accept is prefilled from the read_section that followed within {FollowUpWindow.TotalMinutes} minutes; the rest need a judgement before they join `queries.json`.\n\n");
        table.Append("| id | query | calls | last (UTC) | read after search | books matched (best first) |\n|---|---|---|---|---|---|\n");
        foreach (var c in fresh)
        {
            var id = FormattableString.Invariant($"q{nextId++:D3}");
            var accept = c.Reads.Select(r => new CandidateTarget(r.Book, r.Chapter)).ToList();
            var matched = string.Join(", ", c.BooksMatched.Take(3).Select(b => b.BestScore is { } s ? FormattableString.Invariant($"{b.Slug} ({s:F2})") : b.Slug));
            var note = accept.Count > 0
                ? $"drafted from usage: {c.Calls} call(s); the read that followed is the accept set, confirm it"
                : $"drafted from usage: {c.Calls} call(s), no read followed; fill accept. Matched: {(matched.Length == 0 ? "nothing" : matched)}";
            entries.Add(new CandidateEntry(id, c.Query, null, accept, [], EvalQuery.Usage, note));
            table.Append(CultureInfo.InvariantCulture, $"| {id} | {Escape(c.Query)} | {c.Calls} | {c.LastAt.ToUniversalTime():yyyy-MM-dd HH:mm} | {(accept.Count == 0 ? "—" : string.Join("; ", c.Reads.Select(r => FormattableString.Invariant($"{r.Book} ch {r.Chapter} ×{r.Count}"))))} | {(matched.Length == 0 ? "—" : Escape(matched))} |\n");
        }

        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(auditPath))!);
        await File.WriteAllTextAsync(auditPath, table.ToString(), cancellationToken);
        Console.WriteLine(JsonSerializer.Serialize(entries, CandidateJson));
        Console.Error.WriteLine($"{fresh.Count} candidate(s) of {all.Count} logged queries; audit table at {auditPath}");
        return 0;
    }

    private static string Normalise(string query) => string.Join(' ', query.Trim().ToLowerInvariant().Split(' ', StringSplitOptions.RemoveEmptyEntries));

    private static string Escape(string text) => text.Replace("|", "\\|", StringComparison.Ordinal).ReplaceLineEndings(" ");

    private static string Share(int part, int whole) =>
        whole == 0 ? "0 of 0" : string.Format(CultureInfo.InvariantCulture, "{0} of {1} ({2:P0})", part, whole, (double)part / whole);

    [GeneratedRegex(@"^q(\d+)$", RegexOptions.IgnoreCase)]
    private static partial Regex IdNumber();

    private sealed record CandidateEntry(string Id, string Query, IReadOnlyList<string>? Books, IReadOnlyList<CandidateTarget> Accept, IReadOnlyList<string> Tags, string Source, string Note);

    private sealed record CandidateTarget(string Book, int Chapter);
}
