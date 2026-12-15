namespace Library.Core.Search;

/// <summary>Thrown for a slug that is not in the library; the message names the closest known slugs.</summary>
public sealed class UnknownBookException(string slug, IReadOnlyList<string> suggestions)
    : Exception(BuildMessage(slug, suggestions))
{
    public string Slug { get; } = slug;

    public IReadOnlyList<string> Suggestions { get; } = suggestions;

    private static string BuildMessage(string slug, IReadOnlyList<string> suggestions) =>
        suggestions.Count == 0
            ? $"Unknown book '{slug}'; the library has no books"
            : $"Unknown book '{slug}'; closest slugs: {string.Join(", ", suggestions)}";
}

public sealed class UnknownChapterException(string slug, int chapter, IReadOnlyList<int> known)
    : Exception(BuildMessage(slug, chapter, known))
{
    public string Slug { get; } = slug;

    public int Chapter { get; } = chapter;

    private static string BuildMessage(string slug, int chapter, IReadOnlyList<int> known) =>
        known.Count == 0
            ? $"Book '{slug}' has no chapters indexed"
            : $"Book '{slug}' has no chapter {chapter}; chapters run from {known.Min()} to {known.Max()}";
}
