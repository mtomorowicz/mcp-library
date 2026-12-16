using Library.Core.Text;

namespace Library.Core.Tests.Text;

public sealed class LanguageGuessTests
{
    [Fact]
    public void Recognises_english_and_german_prose_and_stays_undecided_on_code()
    {
        var english = string.Concat(Enumerable.Repeat("The model reads the text and writes a summary of it for you, so that this is useful with the tools. ", 10));
        var german = string.Concat(Enumerable.Repeat("Der Leser liest das Buch und die Kapitel sind nicht lang, mit einer Einleitung, die sich lohnt. ", 10));
        var code = string.Concat(Enumerable.Repeat("x = f(y); z += 1; return q[i] * w;\n", 40));

        LanguageGuess.Guess(english).ShouldBe("en");
        LanguageGuess.Guess(german).ShouldBe("de");
        LanguageGuess.Guess(code).ShouldBeNull();
        LanguageGuess.Guess("").ShouldBeNull();
    }

    [Theory]
    [InlineData("en", "english")]
    [InlineData("en-GB", "english")]
    [InlineData("de", "german")]
    [InlineData("pl", "simple")]
    [InlineData(null, "english")]
    [InlineData("", "english")]
    public void Text_search_configuration_follows_the_language(string? language, string expected)
    {
        TextSearchConfig.For(language).ShouldBe(expected);
    }
}
