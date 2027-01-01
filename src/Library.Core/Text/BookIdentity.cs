using System.Text;
using System.Text.RegularExpressions;

namespace Library.Core.Text;

/// <summary>What identifies a book across formats and editions: a shared ISBN, otherwise a fuzzy match on the normalised title and first author.</summary>
/// <param name="Isbn13s">Every ISBN known for this copy, normalised to 13 digits; a PDF's copyright page lists the print, PDF and EPUB numbers together.</param>
public sealed partial record BookIdentity(string Title, string? FirstAuthor, IReadOnlyList<string> Isbn13s)
{
    public const double TitleThreshold = 0.92;

    public static BookIdentity From(string title, IReadOnlyList<string> authors, string? isbn) => FromAll(title, authors, [isbn]);

    public static BookIdentity FromAll(string title, IReadOnlyList<string> authors, IEnumerable<string?> isbns) =>
        new(title, authors.Count > 0 ? authors[0] : null, isbns.Select(Isbn.ToIsbn13).OfType<string>().Distinct(StringComparer.Ordinal).ToList());

    /// <summary>
    /// A shared ISBN-13 decides on its own. Otherwise the normalised titles must reach the threshold and the normalised
    /// first authors must too (or both be missing): "Inside AI" the PDF and "Inside AI" the EPUB, not two unrelated
    /// "Introduction to..." books by different people. When only one side carries the subtitle, the main titles are compared
    /// instead, but then the author has to match. Different ISBNs do not rule a match out: a PDF often lists only its print
    /// number while the EPUB carries the e-book one. Titles that differ in a number are different books however close
    /// they are otherwise: "C# 10 in a Nutshell" and "C# 12 in a Nutshell", volume 1 and volume 2.
    /// </summary>
    public bool IsSameBookAs(BookIdentity other)
    {
        ArgumentNullException.ThrowIfNull(other);
        if (Isbn13s.Count > 0 && other.Isbn13s.Count > 0 && Isbn13s.Intersect(other.Isbn13s, StringComparer.Ordinal).Any())
        {
            return true;
        }

        var authors = FirstAuthor is null || other.FirstAuthor is null
            ? (FirstAuthor is null && other.FirstAuthor is null ? true : (bool?)null)
            : JaroWinkler.Similarity(SortedWords(FirstAuthor), SortedWords(other.FirstAuthor)) >= TitleThreshold;
        if (authors == false)
        {
            return false;
        }

        if (SameTitle(Title, other.Title))
        {
            return authors == true;
        }

        // Two different subtitles are two books: "A PlusCal User's Manual: C-Syntax" and "…: P-Syntax".
        return authors == true && (HasSubtitle(Title) != HasSubtitle(other.Title)) && SameTitle(MainTitle(Title), MainTitle(other.Title));
    }

    private static bool HasSubtitle(string title) => MainTitle(title).Length < title.Trim().Length;

    private static bool SameTitle(string a, string b)
    {
        var (first, second) = (Normalise(a), Normalise(b));

        // Nothing left to compare (a title of punctuation only) is not a match: two empty strings are "identical".
        if (first.Length == 0 || second.Length == 0 || !Numbers(first).SequenceEqual(Numbers(second), StringComparer.Ordinal))
        {
            return false;
        }

        // "INSIDE A.I." and "Inside AI" are the same letters.
        return first.Replace(" ", "", StringComparison.Ordinal) == second.Replace(" ", "", StringComparison.Ordinal)
            || (JaroWinkler.Similarity(first, second) >= TitleThreshold && SameWords(first, second));
    }

    private static readonly HashSet<string> Fillers = new(StringComparer.Ordinal) { "a", "an", "the", "and", "of", "in", "on", "to", "for", "with" };

    /// <summary>
    /// The similarity of two whole titles rewards a shared beginning: "Programming Rust" and "Programming Ruby" score
    /// 0.95. So the words only one title has are compared one to one. A long word may be spelled a little differently
    /// ("Colour", "Developers"); a short one may not ("Rust" and "Ruby", "C-Syntax" and "P-Syntax"), and a word
    /// without a partner must be a filler.
    /// </summary>
    private static bool SameWords(string first, string second)
    {
        var (left, right) = (first.Split(' ').ToList(), second.Split(' ').ToList());
        left.RemoveAll(right.Remove);
        // Numbers have been compared by value: "2nd" and "Second" are the same one.
        left.RemoveAll(word => Fillers.Contains(word) || IsNumber(word));
        right.RemoveAll(word => Fillers.Contains(word) || IsNumber(word));
        return left.Count == right.Count
            && left.Zip(right).All(pair => Math.Min(pair.First.Length, pair.Second.Length) >= 5 && JaroWinkler.Similarity(pair.First, pair.Second) >= TitleThreshold);
    }

    /// <summary>The numbers a title carries, as digits: "12", "2nd", "second", "II" and "two" all count.</summary>
    private static IEnumerable<string> Numbers(string normalised)
    {
        foreach (var word in normalised.Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            var digits = Digits().Match(word);
            if (digits.Success)
            {
                yield return digits.Value.TrimStart('0');
            }
            else if (NumberWords.TryGetValue(word, out var value))
            {
                yield return value;
            }
        }
    }

    private static bool IsNumber(string word) => Digits().IsMatch(word) || NumberWords.ContainsKey(word);

    // "i", "v" and "x" are left out: they are words and letters far more often than numerals.
    private static readonly Dictionary<string, string> NumberWords = new(StringComparer.Ordinal)
    {
        ["one"] = "1", ["two"] = "2", ["three"] = "3", ["four"] = "4", ["five"] = "5", ["six"] = "6", ["seven"] = "7", ["eight"] = "8", ["nine"] = "9", ["ten"] = "10",
        ["first"] = "1", ["second"] = "2", ["third"] = "3", ["fourth"] = "4", ["fifth"] = "5", ["sixth"] = "6", ["seventh"] = "7", ["eighth"] = "8", ["ninth"] = "9", ["tenth"] = "10",
        ["ii"] = "2", ["iii"] = "3", ["iv"] = "4", ["vi"] = "6", ["vii"] = "7", ["viii"] = "8", ["ix"] = "9", ["xi"] = "11", ["xii"] = "12",
    };

    [GeneratedRegex(@"^\d+")]
    private static partial Regex Digits();

    private static string MainTitle(string title)
    {
        var main = title.Split(':', 2)[0].Trim();
        return main.Length >= 3 ? main : title;
    }

    /// <summary>PDF metadata often writes "Carroll, Lewis" where the EPUB says "Lewis Carroll"; word order does not make a different person.</summary>
    private static string SortedWords(string name) =>
        string.Join(' ', Normalise(name).Split(' ', StringSplitOptions.RemoveEmptyEntries).Where(w => w.Length > 1 || !char.IsLetter(w[0])).Order(StringComparer.Ordinal));

    /// <summary>
    /// Lower-case letters and digits with single spaces, accented Latin folded to ASCII, a plus or hash kept behind a letter; subtitles after a colon and
    /// edition markers are kept, because they do differ between editions. Letters of other scripts stay as they are:
    /// dropping them made every Cyrillic, Greek or CJK title the same empty string.
    /// </summary>
    public static string Normalise(string text)
    {
        var folded = AsciiFold.Fold(text);
        var sb = new StringBuilder(folded.Length);
        var space = true;
        foreach (var c in folded)
        {
            // The sign of a language name stays with it: "C", "C++" and "C#" are three subjects, and so are "TLA" and "TLA+".
            if (char.IsLetterOrDigit(c) || (c is '+' or '#' && !space))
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

public static partial class Isbn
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

        return "978" + digits[..9] + CheckDigit13("978" + digits[..9]);
    }

    /// <summary>
    /// The ISBNs printed in free text, such as a copyright page, normalised to 13 digits in order of appearance. A 13-digit
    /// number must start with 978 or 979 and check out; a 10-digit one must follow the word ISBN and check out, because
    /// ten digits with a valid check digit occur by chance in ordinary numbers.
    /// </summary>
    public static IReadOnlyList<string> FindAll(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var found = new List<string>();
        foreach (Match match in Candidate().Matches(text))
        {
            var raw = match.Groups["isbn"].Value;
            var digits = new string(raw.Where(c => char.IsAsciiDigit(c) || c is 'X' or 'x').Select(char.ToUpperInvariant).ToArray());
            string? isbn13 = digits.Length switch
            {
                13 when digits.StartsWith("978", StringComparison.Ordinal) || digits.StartsWith("979", StringComparison.Ordinal) => IsValid13(digits) ? digits : null,
                10 when match.Groups["label"].Success => IsValid10(digits) ? ToIsbn13(digits) : null,
                _ => null,
            };
            if (isbn13 is not null && !found.Contains(isbn13, StringComparer.Ordinal))
            {
                found.Add(isbn13);
            }
        }

        return found;
    }

    private static bool IsValid13(string digits)
    {
        if (digits.Length != 13 || !digits.All(char.IsAsciiDigit))
        {
            return false;
        }

        return digits[12] == CheckDigit13(digits[..12]);
    }

    private static bool IsValid10(string digits)
    {
        if (digits.Length != 10 || !digits[..9].All(char.IsAsciiDigit) || !(char.IsAsciiDigit(digits[9]) || digits[9] == 'X'))
        {
            return false;
        }

        var sum = 0;
        for (var i = 0; i < 9; i++)
        {
            sum += (digits[i] - '0') * (10 - i);
        }

        sum += digits[9] == 'X' ? 10 : digits[9] - '0';
        return sum % 11 == 0;
    }

    private static char CheckDigit13(string twelve)
    {
        var sum = 0;
        for (var i = 0; i < 12; i++)
        {
            sum += (twelve[i] - '0') * (i % 2 == 0 ? 1 : 3);
        }

        return (char)('0' + (10 - sum % 10) % 10);
    }

    [GeneratedRegex(@"(?<label>ISBN(?:-1[03])?[:\s]*)?(?<![\dX-])(?<isbn>97[89][-\s]?\d{1,5}[-\s]?\d{1,7}[-\s]?\d{1,7}[-\s]?\d|\d{1,5}[-\s]?\d{1,7}[-\s]?\d{1,7}[-\s]?[\dX])(?![\dX-])", RegexOptions.IgnoreCase)]
    private static partial Regex Candidate();
}
