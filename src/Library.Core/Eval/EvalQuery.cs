using System.Text.Json;
using System.Text.Json.Serialization;

namespace Library.Core.Eval;

public sealed record EvalTarget(string Book, int Chapter);

/// <param name="Books">Restricts the search to these slugs; null searches the whole shelf.</param>
/// <param name="Accept">Every chapter that counts as a hit. Empty means any chapter of <paramref name="Books"/> counts.</param>
/// <param name="Note">An audit finding carried into every report, such as why a miss is accepted as known.</param>
/// <param name="Source">Where the query came from: written by hand, or drafted from the usage log.</param>
public sealed record EvalQuery(string Id, string Query, IReadOnlyList<string>? Books, IReadOnlyList<EvalTarget> Accept, IReadOnlyList<string> Tags, string? Note = null, string Source = EvalQuery.Manual)
{
    public const string Manual = "manual";
    public const string Usage = "usage";

    public bool Accepts(string book, int chapter) =>
        Accept.Count == 0
            ? AcceptsBook(book)
            : Accept.Any(a => string.Equals(a.Book, book, StringComparison.OrdinalIgnoreCase) && a.Chapter == chapter);

    public bool AcceptsBook(string book) =>
        Accept.Count == 0
            ? Books!.Contains(book, StringComparer.OrdinalIgnoreCase)
            : Accept.Any(a => string.Equals(a.Book, book, StringComparison.OrdinalIgnoreCase));
}

public static class EvalQuerySet
{
    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
    };

    /// <exception cref="FormatException">An entry is malformed; the message names it.</exception>
    public static IReadOnlyList<EvalQuery> Parse(string json)
    {
        List<Entry>? entries;
        try
        {
            entries = JsonSerializer.Deserialize<List<Entry>>(json, Json);
        }
        catch (JsonException ex)
        {
            throw new FormatException("The query set is not valid JSON: " + ex.Message, ex);
        }

        if (entries is null || entries.Count == 0)
        {
            throw new FormatException("The query set is empty");
        }

        var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var queries = new List<EvalQuery>(entries.Count);
        for (var i = 0; i < entries.Count; i++)
        {
            var e = entries[i];
            var label = string.IsNullOrWhiteSpace(e.Id) ? $"entry {i + 1}" : e.Id;
            if (string.IsNullOrWhiteSpace(e.Id))
            {
                throw new FormatException($"{label} has no id");
            }

            if (!ids.Add(e.Id))
            {
                throw new FormatException($"{label}: duplicate id");
            }

            if (string.IsNullOrWhiteSpace(e.Query))
            {
                throw new FormatException($"{label} has no query");
            }

            var books = e.Books is { Count: > 0 } ? e.Books.Where(b => !string.IsNullOrWhiteSpace(b)).ToList() : null;
            var accept = (e.Accept ?? []).Select(a =>
                string.IsNullOrWhiteSpace(a.Book) || a.Chapter is null
                    ? throw new FormatException($"{label}: every accept entry needs book and chapter")
                    : new EvalTarget(a.Book, a.Chapter.Value)).ToList();
            if (books is null && accept.Count == 0)
            {
                throw new FormatException($"{label} needs books or accept");
            }

            var source = string.IsNullOrWhiteSpace(e.Source) ? EvalQuery.Manual : e.Source.Trim().ToLowerInvariant();
            if (source is not (EvalQuery.Manual or EvalQuery.Usage))
            {
                throw new FormatException($"{label}: source must be {EvalQuery.Manual} or {EvalQuery.Usage}");
            }

            queries.Add(new EvalQuery(e.Id, e.Query.Trim(), books, accept, e.Tags ?? [], string.IsNullOrWhiteSpace(e.Note) ? null : e.Note.Trim(), source));
        }

        return queries;
    }

    private sealed record Entry(string? Id, string? Query, List<string>? Books, List<Target>? Accept, List<string>? Tags, string? Note, string? Source);

    private sealed record Target(string? Book, [property: JsonPropertyName("chapter")] int? Chapter);
}
