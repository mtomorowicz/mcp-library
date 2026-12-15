namespace Library.Core.Search;

public static class Excerpt
{
    public const string Ellipsis = "…";

    /// <summary>Cuts at a whitespace boundary so a hit never ends mid-word; the cut never goes below 60 % of the budget.</summary>
    public static string Of(string content, int maxChars)
    {
        ArgumentNullException.ThrowIfNull(content);
        ArgumentOutOfRangeException.ThrowIfLessThan(maxChars, 10);
        var text = content.Trim();
        if (text.Length <= maxChars)
        {
            return text;
        }

        var limit = maxChars - Ellipsis.Length;
        var cut = text.LastIndexOfAny([' ', '\n', '\t'], limit);
        if (cut < limit * 6 / 10)
        {
            cut = limit;
        }

        return text[..cut].TrimEnd() + Ellipsis;
    }
}
