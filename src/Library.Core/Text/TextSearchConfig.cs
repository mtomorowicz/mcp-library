namespace Library.Core.Text;

/// <summary>Maps a book's ISO 639-1 language to the PostgreSQL text-search configuration used for its chunks' <c>tsvector</c>.</summary>
public static class TextSearchConfig
{
    public const string Default = "english";

    private static readonly Dictionary<string, string> ByLanguage = new(StringComparer.OrdinalIgnoreCase)
    {
        ["en"] = "english",
        ["de"] = "german",
        ["fr"] = "french",
        ["es"] = "spanish",
        ["it"] = "italian",
        ["pt"] = "portuguese",
        ["nl"] = "dutch",
        ["ru"] = "russian",
        ["sv"] = "swedish",
        ["da"] = "danish",
        ["no"] = "norwegian",
        ["fi"] = "finnish",
        ["hu"] = "hungarian",
        ["tr"] = "turkish",
    };

    /// <summary>Languages PostgreSQL ships no stemmer for (Polish among them) fall back to <c>simple</c>: exact words, no stemming, still indexed.</summary>
    public static string For(string? language)
    {
        if (string.IsNullOrWhiteSpace(language))
        {
            return Default;
        }

        var code = language.Split('-', '_')[0];
        return ByLanguage.TryGetValue(code, out var config) ? config : "simple";
    }
}
