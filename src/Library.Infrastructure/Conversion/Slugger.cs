using System.Text;
using System.Text.RegularExpressions;
using Library.Core.Text;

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

        // Language names would otherwise lose their symbol: "C# in Depth" must not become "c-in-depth".
        main = Symbols().Replace(main, m => m.Groups["letter"].Value + (m.Groups["symbol"].Value == "#" ? " sharp" : " plus plus"));

        // Invariant globalization makes Normalize(FormD) a no-op for accents, hence the explicit fold.
        var folded = AsciiFold.Fold(main);
        var builder = new StringBuilder(folded.Length);
        foreach (var c in folded)
        {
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

    /// <summary>True for what <see cref="FromTitle"/> could have made; a slug typed by a person becomes a folder name.</summary>
    public static bool IsSlug(string text) => text.Length <= MaxLength && Plain().IsMatch(text);

    /// <summary>A slug not used by a different book under the Markdown root; the same source keeps its slug.</summary>
    /// <param name="reserved">Slugs promised to other books of the same run, which are not on the disk yet.</param>
    public static string Unique(string markdownRoot, string title, string sourceSha256, IReadOnlySet<string>? reserved = null)
    {
        var slug = FromTitle(title);
        var candidate = slug;
        for (var i = 2; ; i++)
        {
            if (reserved?.Contains(candidate) != true && IsFree(markdownRoot, candidate, sourceSha256))
            {
                return candidate;
            }

            candidate = FormattableString.Invariant($"{slug}-{i}");
        }
    }

    private static bool IsFree(string markdownRoot, string candidate, string sourceSha256)
    {
        if (!Directory.Exists(Path.Combine(markdownRoot, candidate)))
        {
            return true;
        }

        // No manifest means an orphan of a failed run, not another book: the conversion replaces it. A manifest that
        // cannot be read is a book all the same: the file is edited by hand, and one typo must not cost the folder.
        var manifestPath = Path.Combine(markdownRoot, candidate, "book.json");
        return !File.Exists(manifestPath) || BookManifestFile.TryRead(manifestPath)?.Book.SourceSha256 == sourceSha256;
    }

    [GeneratedRegex(@"^[a-z0-9]+(-[a-z0-9]+)*\z")]
    private static partial Regex Plain();

    [GeneratedRegex("-{2,}")]
    private static partial Regex Dashes();

    [GeneratedRegex(@"(?<![\p{L}\d])(?<letter>[A-Za-z])(?<symbol>#|\+\+)(?![\p{L}\d])")]
    private static partial Regex Symbols();
}
