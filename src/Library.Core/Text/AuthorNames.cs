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
            .Select(n => n.Trim(' ', '.', ';'))
            .Where(n => n.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    [GeneratedRegex(@"\s*(?:;|&|\band\b|\bwith\b|,\s+(?=[A-Z][a-z]+\s+[A-Z]))\s*", RegexOptions.IgnoreCase)]
    private static partial Regex Separator();
}
