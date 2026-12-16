using System.CommandLine;
using System.Globalization;
using Library.Core.Abstractions;
using Microsoft.Extensions.DependencyInjection;

namespace Library.Ingest.Commands;

internal static class UsageCommand
{
    public static readonly TimeSpan FollowUpWindow = TimeSpan.FromMinutes(10);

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
        var command = new Command("usage", "How the MCP tools were used: calls per tool per day, top queries, searches followed by a read, sessions without a call.")
        {
            since,
        };
        command.SetAction(async (parseResult, cancellationToken) =>
        {
            var from = parseResult.GetValue(since) ?? services.GetRequiredService<TimeProvider>().GetUtcNow().AddDays(-7);
            var report = await services.GetRequiredService<IUsageLog>().ReportAsync(from, FollowUpWindow, cancellationToken);

            Console.WriteLine(string.Format(CultureInfo.InvariantCulture, "Usage since {0:yyyy-MM-dd HH:mm} UTC: {1} tool calls, {2} sessions", from.ToUniversalTime(), report.Calls, report.Sessions));
            if (report.Calls == 0 && report.Sessions == 0)
            {
                return 0;
            }

            Console.WriteLine();
            Console.WriteLine($"{"day",-10}  {"tool",-16} {"calls",5}");
            foreach (var row in report.PerDay)
            {
                Console.WriteLine(string.Format(CultureInfo.InvariantCulture, "{0:yyyy-MM-dd}  {1,-16} {2,5}", row.Day, row.Tool, row.Calls));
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
            return 0;
        });
        return command;
    }

    private static string Share(int part, int whole) =>
        whole == 0 ? "0 of 0" : string.Format(CultureInfo.InvariantCulture, "{0} of {1} ({2:P0})", part, whole, (double)part / whole);
}
