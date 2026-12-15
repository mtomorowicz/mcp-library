using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Library.Infrastructure.Conversion;

public static partial class Slugger
{
    private const int MaxLength = 60;

    /// <summary>Kebab-case from the main title (the part before a colon), ASCII only, at most 60 characters.</summary>
    public static string FromTitle(string title)
    {
        var main = title.Split(':', 2)[0];
        if (main.Trim().Length < 3)
        {
            main = title;
        }

        var normalised = main.Normalize(NormalizationForm.FormD);
        var builder = new StringBuilder(normalised.Length);
        foreach (var c in normalised)
        {
            if (CharUnicodeInfo.GetUnicodeCategory(c) == UnicodeCategory.NonSpacingMark)
            {
                continue;
            }

            builder.Append(char.IsAsciiLetterOrDigit(c) ? char.ToLowerInvariant(c) : '-');
        }

        var slug = Dashes().Replace(builder.ToString(), "-").Trim('-');
        if (slug.Length > MaxLength)
        {
            slug = slug[..MaxLength];
            var cut = slug.LastIndexOf('-');
            if (cut > 20)
            {
                slug = slug[..cut];
            }
        }

        return slug.Length == 0 ? "untitled" : slug;
    }

    /// <summary>A slug not used by a different book under the Markdown root; the same source keeps its slug.</summary>
    public static string Unique(string markdownRoot, string title, string sourceSha256)
    {
        var slug = FromTitle(title);
        var candidate = slug;
        for (var i = 2; ; i++)
        {
            var manifestPath = Path.Combine(markdownRoot, candidate, "book.json");
            if (!Directory.Exists(Path.Combine(markdownRoot, candidate)))
            {
                return candidate;
            }

            // No readable manifest means an orphan of a failed run, not another book: the conversion replaces it.
            var manifest = File.Exists(manifestPath) ? BookManifestFile.TryRead(manifestPath) : null;
            if (manifest is null || manifest.Book.SourceSha256 == sourceSha256)
            {
                return candidate;
            }

            candidate = FormattableString.Invariant($"{slug}-{i}");
        }
    }

    [GeneratedRegex("-{2,}")]
    private static partial Regex Dashes();
}
