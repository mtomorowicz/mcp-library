using System.CommandLine;
using System.Globalization;
using Library.Core.Model;
using Library.Core.Search;
using Library.Infrastructure.Search;
using Microsoft.Extensions.DependencyInjection;

namespace Library.Ingest.Commands;

internal static class SearchCommand
{
    public static Command Create(IServiceProvider services)
    {
        var query = new Argument<string>("query") { Description = "Natural-language question or keywords; websearch syntax (quotes, -term, OR) works for the lexical channel; quote a flag that is to be found, \"-deadlock\"." };
        var books = new Option<string[]>("--book", "-b") { Description = "Restrict to these book slugs (repeatable).", AllowMultipleArgumentsPerToken = true };
        var mode = new Option<string>("--mode", "-m") { Description = "hybrid, dense or lexical.", DefaultValueFactory = _ => "hybrid" };
        mode.AcceptOnlyFromAmong("hybrid", "dense", "lexical");
        var top = new Option<int>("--top", "-k") { Description = "Hits to show.", DefaultValueFactory = _ => 8 };
        var noRerank = new Option<bool>("--no-rerank") { Description = "Return the fused order without the cross-encoder." };

        var command = new Command("search", "Run a search against the index the way the MCP tool does and print the hits.")
        {
            query, books, mode, top, noRerank,
        };
        command.SetAction(async (parseResult, cancellationToken) =>
        {
            if (!DatabaseGate.TryRead(services))
            {
                return 2;
            }

            var request = new SearchRequest(
                parseResult.GetValue(query)!,
                parseResult.GetValue(top),
                parseResult.GetValue(books) is { Length: > 0 } slugs ? slugs : null,
                Enum.Parse<SearchMode>(parseResult.GetValue(mode)!, ignoreCase: true),
                Rerank: !parseResult.GetValue(noRerank));

            IReadOnlyList<SearchHit> hits;
            try
            {
                hits = await services.GetRequiredService<SearchService>().SearchAsync(request, cancellationToken);
            }
            catch (UnknownBookException ex)
            {
                Console.Error.WriteLine(ex.Message);
                return 2;
            }

            if (hits.Count == 0)
            {
                Console.WriteLine("No hits");
                return 0;
            }

            Console.WriteLine($"{"#",2} {"score",8}  {"book",-36} {"ch",3} {"chunk",5}  heading");
            for (var i = 0; i < hits.Count; i++)
            {
                var hit = hits[i];
                Console.WriteLine(string.Format(CultureInfo.InvariantCulture, "{0,2} {1,8:F4}  {2,-36} {3,3} {4,5}  {5}", i + 1, hit.Score, hit.Book, hit.Chapter, hit.ChunkOrdinal, hit.HeadingPath));
                Console.WriteLine("            " + Excerpt.Of(hit.Excerpt.ReplaceLineEndings(" "), 160));
            }

            return 0;
        });
        return command;
    }
}
