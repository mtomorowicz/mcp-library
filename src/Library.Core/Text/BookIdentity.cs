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

        if (authors != true)
        {
            return false;
        }

        if (SameTitle(Title, other.Title))
        {
            return true;
        }

        var (main, subtitle) = Parts(Title);
        var (otherMain, otherSubtitle) = Parts(other.Title);
        if ((subtitle is null && otherSubtitle is null) || !SameTitle(main, otherMain))
        {
            return false;
        }

        // One copy carries the subtitle and the other does not, or carries more of it ("The Hard Parts" and "The Hard
        // Parts: Modern Trade-Off Analyses"). Two subtitles that each say something the other does not are two books:
        // "A PlusCal User's Manual: C-Syntax" and "…: P-Syntax". So are two of which one names an edition or a
        // volume the other does not: "Model Checking" and "Model Checking: Second Edition".
        var (words, otherWords) = (SubtitleWords(subtitle ?? ""), SubtitleWords(otherSubtitle ?? ""));
        if (!words.IsSubsetOf(otherWords) && !otherWords.IsSubsetOf(words))
        {
            return false;
        }

        words.SymmetricExceptWith(otherWords);
        return !words.Any(word => word is "edition" or "ed" or "edn" or "volume" or "vol" or "part");
    }

    private static (string Main, string? Subtitle) Parts(string title)
    {
        var main = MainTitle(title);
        return main.Length < title.Trim().Length ? (main, title.Trim()[main.Length..]) : (main, null);
    }

    private static HashSet<string> SubtitleWords(string subtitle) =>
        Canonical(Normalise(subtitle)).Split(' ', StringSplitOptions.RemoveEmptyEntries).Where(word => !Fillers.Contains(word)).ToHashSet(StringComparer.Ordinal);

    private static bool SameTitle(string a, string b)
    {
        var (first, second) = (Canonical(Normalise(a)), Canonical(Normalise(b)));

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
    /// 0.95. So the words only one title has are compared one to one. A long word may differ in one letter
    /// ("Colour", "Developers"), not in more ("Angular" and "AngularJS", "Statistics" and "Statistical"); a short one
    /// may not differ ("Rust" and "Ruby", "C-Syntax" and "P-Syntax"), and a word without a partner must be a filler.
    /// </summary>
    private static bool SameWords(string first, string second)
    {
        var (left, right) = (first.Split(' ').ToList(), second.Split(' ').ToList());
        left.RemoveAll(right.Remove);
        // Numbers have been compared by value: "2nd" and "Second" are the same one.
        left.RemoveAll(word => Fillers.Contains(word) || IsNumber(word));
        right.RemoveAll(word => Fillers.Contains(word) || IsNumber(word));
        return left.Count == right.Count
            && left.Zip(right).All(pair => Math.Min(pair.First.Length, pair.Second.Length) >= 5 && OneLetterApart(pair.First, pair.Second));
    }

    private static bool OneLetterApart(string a, string b)
    {
        var (shorter, longer) = a.Length <= b.Length ? (a, b) : (b, a);
        if (longer.Length - shorter.Length > 1)
        {
            return false;
        }

        var start = 0;
        while (start < shorter.Length && shorter[start] == longer[start])
        {
            start++;
        }

        // A slip of the hand falls anywhere; a word that differs where it begins is another word: "Reasoned" and
        // "Seasoned", "Python" and "Cython", "React" and "Preact", "MySQL" and "MSSQL".
        if (start < 2)
        {
            return false;
        }

        // Past the first difference the rest must agree: one letter more in the longer word, one letter changed, or
        // two letters that changed places.
        var skip = longer.Length > shorter.Length ? 0 : 1;
        return start == shorter.Length
            || shorter.AsSpan(start + skip).SequenceEqual(longer.AsSpan(start + 1))
            || (skip == 1 && start + 1 < shorter.Length && shorter[start] == longer[start + 1] && shorter[start + 1] == longer[start] && shorter.AsSpan(start + 2).SequenceEqual(longer.AsSpan(start + 2)));
    }

    /// <summary>A number reads the same however it is written: "4th", "Fourth" and "4" are "4".</summary>
    private static string Canonical(string normalised) =>
        string.Join(' ', normalised.Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(word =>
            Ordinal().Match(word) is { Success: true } ordinal ? ordinal.Groups["digits"].Value : NumberWords.GetValueOrDefault(word, word)));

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

    [GeneratedRegex(@"^0*(?<digits>\d+)(?:st|nd|rd|th)?$")]
    private static partial Regex Ordinal();

    private static string MainTitle(string title)
    {
        var main = title.Split(':', 2)[0].Trim();
        return main.Length >= 3 ? main : title;
    }

    /// <summary>PDF metadata often writes "Carroll, Lewis" where the EPUB says "Lewis Carroll"; word order does not make a different person.</summary>
    private static string SortedWords(string name) =>
        string.Join(' ', Normalise(name).Split(' ', StringSplitOptions.RemoveEmptyEntries).Where(w => w.Length > 1 || !char.IsLetter(w[0])).Order(StringComparer.Ordinal));

    /// <summary>
    /// Lower-case letters and digits with single spaces, accented Latin folded to ASCII, a plus or hash kept behind a name of one or two letters; subtitles after a colon and
    /// edition markers are kept, because they do differ between editions. Letters of other scripts stay as they are:
    /// dropping them made every Cyrillic, Greek or CJK title the same empty string.
    /// </summary>
    public static string Normalise(string text)
    {
        // The sharp of music is how some title pages print "C#".
        var folded = AsciiFold.Fold(text.Replace('\u266f', '#'));
        var sb = new StringBuilder(folded.Length);
        var word = 0;
        var sign = false;
        foreach (var c in folded)
        {
            // The sign of a language named by a letter or two stays with it: "C", "C++" and "C#" are three subjects.
            // Behind a longer name it is spelling: "TLA+", "TLA +" and "TLA" are one.
            if (char.IsLetterOrDigit(c) && !sign)
            {
                sb.Append(char.ToLowerInvariant(c));
                word++;
            }
            else if (c is '+' or '#' && word is 1 or 2)
            {
                sb.Append(c);
                sign = true;
            }
            else
            {
                if (word > 0)
                {
                    sb.Append(' ');
                }

                (word, sign) = (0, false);
                if (char.IsLetterOrDigit(c))
                {
                    sb.Append(char.ToLowerInvariant(c));
                    word = 1;
                }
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
