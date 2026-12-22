using System.Text.RegularExpressions;

namespace Library.Core.Text;

/// <summary>PDF metadata puts every author in one field ("Robb Wilson with Josh Tyson", "A, B and C"); the catalogue wants one name per entry.</summary>
public static partial class AuthorNames
{
    public static IReadOnlyList<string> Split(string? field)
    {
        if (string.IsNullOrWhiteSpace(field))
        {
            return [];
        }

        return Separator().Split(field)
            .SelectMany(SplitAtCommas)
            .Select(n => n.Trim(' ', '.', ';'))
            .Where(n => n.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    /// <summary>
    /// A comma separates people only when a full name stands on each side of it: "Ann Author, Bob Builder" is two,
    /// "Martin, Robert C." and "Carroll, Lewis" are one person written surname first.
    /// </summary>
    private static string[] SplitAtCommas(string names)
    {
        var parts = names.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        return parts.Length > 1 && parts.All(p => p.Contains(' ', StringComparison.Ordinal)) ? parts : [names];
    }

    [GeneratedRegex(@"\s*(?:;|&|\band\b|\bwith\b)\s*", RegexOptions.IgnoreCase)]
    private static partial Regex Separator();
}
