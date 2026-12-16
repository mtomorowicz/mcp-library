namespace Library.Core.Text;

/// <summary>
/// A stop-word vote over the first part of a text, for books whose metadata names no language. It separates the
/// languages a technical shelf is likely to hold; it is a fallback with a warning, never a replacement for <c>dc:language</c>.
/// </summary>
public static class LanguageGuess
{
    private const int SampleChars = 20_000;

    private static readonly (string Code, string[] Words)[] Profiles =
    [
        ("en", ["the", "and", "of", "to", "is", "that", "with", "for", "you", "this"]),
        ("de", ["der", "die", "und", "das", "ist", "nicht", "mit", "ein", "eine", "sich"]),
        ("fr", ["le", "la", "les", "et", "des", "est", "une", "pour", "dans", "que"]),
        ("es", ["el", "la", "los", "las", "es", "una", "para", "con", "que", "por"]),
        ("it", ["il", "la", "di", "che", "un", "una", "per", "non", "sono", "anche"]),
        ("pt", ["os", "as", "que", "um", "uma", "para", "com", "não", "mais", "como"]),
        ("nl", ["de", "het", "een", "en", "van", "is", "dat", "niet", "met", "zijn"]),
        ("pl", ["nie", "na", "do", "się", "jest", "że", "jak", "oraz", "ale", "tym"]),
    ];

    // Single-letter words are left out of every profile: code and formulas are full of them.

    /// <returns>An ISO 639-1 code when one language clearly leads, otherwise null.</returns>
    public static string? Guess(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var sample = text.Length > SampleChars ? text[..SampleChars] : text;
        var counts = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var token in sample.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))
        {
            var word = token.Trim('.', ',', ';', ':', '!', '?', '"', '\'', '(', ')', '[', ']', '*', '#', '`').ToLowerInvariant();
            if (word.Length is > 0 and <= 5)
            {
                counts[word] = counts.GetValueOrDefault(word) + 1;
            }
        }

        var scored = Profiles
            .Select(p => (p.Code, Score: p.Words.Sum(w => counts.GetValueOrDefault(w))))
            .OrderByDescending(s => s.Score)
            .ToList();
        var best = scored[0];
        var runnerUp = scored[1];
        return best.Score >= 20 && best.Score >= runnerUp.Score * 1.5 ? best.Code : null;
    }
}
