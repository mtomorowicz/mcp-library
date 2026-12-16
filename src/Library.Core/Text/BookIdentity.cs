using System.Globalization;
using System.Text;

namespace Library.Core.Text;

/// <summary>What identifies a book across formats and editions: an ISBN when both sides carry one, otherwise a fuzzy match on the normalised title and first author.</summary>
public sealed record BookIdentity(string Title, string? FirstAuthor, string? Isbn13)
{
    public const double TitleThreshold = 0.92;

    public static BookIdentity From(string title, IReadOnlyList<string> authors, string? isbn) =>
        new(title, authors.Count > 0 ? authors[0] : null, Isbn.ToIsbn13(isbn));

    /// <summary>
    /// Same ISBN-13 decides on its own. Without one on both sides, the normalised titles must reach the threshold and the
    /// normalised first authors must too (or both be missing): "Inside AI" the PDF and "Inside AI" the EPUB, not two unrelated
    /// "Introduction to..." books by different people. When only one side carries the subtitle, the main titles are compared
    /// instead, but then the author has to match.
    /// </summary>
    public bool IsSameBookAs(BookIdentity other)
    {
        ArgumentNullException.ThrowIfNull(other);
        if (Isbn13 is not null && other.Isbn13 is not null)
        {
            return string.Equals(Isbn13, other.Isbn13, StringComparison.Ordinal);
        }

        var authors = FirstAuthor is null || other.FirstAuthor is null
            ? (FirstAuthor is null && other.FirstAuthor is null ? true : (bool?)null)
            : JaroWinkler.Similarity(SortedWords(FirstAuthor), SortedWords(other.FirstAuthor)) >= TitleThreshold;
        if (authors == false)
        {
            return false;
        }

        if (JaroWinkler.Similarity(Normalise(Title), Normalise(other.Title)) >= TitleThreshold)
        {
            return authors == true;
        }

        return authors == true && JaroWinkler.Similarity(Normalise(MainTitle(Title)), Normalise(MainTitle(other.Title))) >= TitleThreshold;
    }

    private static string MainTitle(string title)
    {
        var main = title.Split(':', 2)[0].Trim();
        return main.Length >= 3 ? main : title;
    }

    /// <summary>PDF metadata often writes "Carroll, Lewis" where the EPUB says "Lewis Carroll"; word order does not make a different person.</summary>
    private static string SortedWords(string name) =>
        string.Join(' ', Normalise(name).Split(' ', StringSplitOptions.RemoveEmptyEntries).Where(w => w.Length > 1 || !char.IsLetter(w[0])).Order(StringComparer.Ordinal));

    /// <summary>Lower-case ASCII letters and digits with single spaces; subtitles after a colon and edition markers are kept, because they do differ between editions.</summary>
    public static string Normalise(string text)
    {
        var folded = AsciiFold.Fold(text);
        var sb = new StringBuilder(folded.Length);
        var space = true;
        foreach (var c in folded)
        {
            if (char.IsAsciiLetterOrDigit(c))
            {
                sb.Append(char.ToLowerInvariant(c));
                space = false;
            }
            else if (!space)
            {
                sb.Append(' ');
                space = true;
            }
        }

        return sb.ToString().Trim();
    }
}

public static class Isbn
{
    /// <summary>Digits only; a valid ISBN-10 is converted so both forms of one book compare equal. Anything else is null.</summary>
    public static string? ToIsbn13(string? isbn)
    {
        if (string.IsNullOrWhiteSpace(isbn))
        {
            return null;
        }

        var digits = new string(isbn.Where(c => char.IsAsciiDigit(c) || c is 'X' or 'x').Select(char.ToUpperInvariant).ToArray());
        if (digits.Length == 13 && digits.All(char.IsAsciiDigit))
        {
            return digits;
        }

        if (digits.Length != 10)
        {
            return null;
        }

        var core = "978" + digits[..9];
        var sum = 0;
        for (var i = 0; i < 12; i++)
        {
            sum += (core[i] - '0') * (i % 2 == 0 ? 1 : 3);
        }

        return core + ((10 - sum % 10) % 10).ToString(CultureInfo.InvariantCulture);
    }
}
