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

/// <summary>Thrown for a tag no book carries; the message names the tags in use.</summary>
public sealed class UnknownTagException(string tag, IReadOnlyList<string> inUse)
    : Exception(inUse.Count == 0
        ? $"No book carries the tag '{tag}'; no book has tags yet"
        : $"No book carries the tag '{tag}'; tags in use: {string.Join(", ", inUse)}")
{
    public string Tag { get; } = tag;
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
