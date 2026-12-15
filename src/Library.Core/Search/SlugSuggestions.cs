namespace Library.Core.Search;

/// <summary>Closest known slugs for an unknown one, so a tool error can name what the caller probably meant.</summary>
public static class SlugSuggestions
{
    public static IReadOnlyList<string> Nearest(string slug, IEnumerable<string> known, int count = 3)
    {
        ArgumentNullException.ThrowIfNull(slug);
        var needle = slug.Trim().ToLowerInvariant();
        return known
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Select(candidate => (Slug: candidate, Distance: Distance(needle, candidate.ToLowerInvariant())))
            .OrderBy(c => c.Distance)
            .ThenBy(c => c.Slug, StringComparer.Ordinal)
            .Take(count)
            .Select(c => c.Slug)
            .ToList();
    }

    /// <summary>A substring match outranks any edit distance: "agents" should suggest every agents book before a near-miss slug.</summary>
    private static int Distance(string needle, string candidate) =>
        needle.Length > 0 && candidate.Contains(needle, StringComparison.Ordinal) ? 0 : Levenshtein(needle, candidate) + 1;

    public static int Levenshtein(string a, string b)
    {
        ArgumentNullException.ThrowIfNull(a);
        ArgumentNullException.ThrowIfNull(b);
        var previous = new int[b.Length + 1];
        var current = new int[b.Length + 1];
        for (var j = 0; j <= b.Length; j++)
        {
            previous[j] = j;
        }

        for (var i = 1; i <= a.Length; i++)
        {
            current[0] = i;
            for (var j = 1; j <= b.Length; j++)
            {
                var cost = a[i - 1] == b[j - 1] ? 0 : 1;
                current[j] = Math.Min(Math.Min(current[j - 1] + 1, previous[j] + 1), previous[j - 1] + cost);
            }

            (previous, current) = (current, previous);
        }

        return previous[b.Length];
    }
}
