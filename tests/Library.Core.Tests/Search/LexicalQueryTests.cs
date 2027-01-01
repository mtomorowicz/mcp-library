using Library.Core.Search;

namespace Library.Core.Tests.Search;

public sealed class LexicalQueryTests
{
    [Theory]
    [InlineData("weak fairness", "weak fairness")]
    [InlineData("  \"strong fairness\"   OR   liveness ", "\"strong fairness\" OR liveness")]
    [InlineData("zebra -stripes", "zebra -stripes")]
    [InlineData("zebra-striped horse", "zebra-striped horse")]
    [InlineData("leads-to property", "leads-to property")]
    // A minus that is arithmetic, an arrow or part of a flag's spelling is not an exclusion.
    [InlineData("x' = x - 1 primed variable", "1 primed variable")]
    [InlineData("docker run --rm -d image", "docker run rm image")]
    [InlineData("git commit -m message -C", "git commit message C")]
    [InlineData("a -> b mapping", "mapping")]
    // Only exclusions: the words themselves are meant.
    [InlineData("-deadlock", "deadlock")]
    [InlineData("-deadlock -workers", "deadlock workers")]
    [InlineData("TLC \"-deadlock\" option", "TLC \"-deadlock\" option")]
    [InlineData("\"TLC -deadlock\" option", "\"TLC -deadlock\" option")]
    // One letter inside punctuation, or in lower case, is a variable; a capital or a digit is a name.
    [InlineData("what does []<>P mean", "what does mean")]
    [InlineData("WF_vars(Next) and <<a, b>>", "WF_vars(Next) and")]
    [InlineData("C programming", "C programming")]
    [InlineData("is C# like F#?", "is C# like F#?")]
    [InlineData("Python 3 and plan B", "Python 3 and plan B")]
    [InlineData("□◇P ⇒ Spec", "Spec")]
    public void Keeps_the_words_and_drops_what_would_be_misread(string query, string expected)
    {
        LexicalQuery.Prepare(query).ShouldBe(expected);
    }

    [Theory]
    [InlineData("[]<>P")]
    [InlineData("x' = x + y")]
    [InlineData("/\\ \\/ ~> |->")]
    [InlineData("<<a, b>>")]
    [InlineData("- -- ->")]
    [InlineData("   ")]
    public void A_query_without_a_word_has_nothing_to_look_up(string query)
    {
        LexicalQuery.Prepare(query).ShouldBeNull();
    }

    [Fact]
    public void A_pasted_paragraph_is_cut_to_its_first_words()
    {
        var query = string.Join(' ', Enumerable.Range(1, 500).Select(i => $"word{i}"));

        LexicalQuery.Prepare(query)!.Split(' ').ShouldBe(Enumerable.Range(1, LexicalQuery.MaxWords).Select(i => $"word{i}"));
    }

    [Theory]
    [InlineData("zebra -stripes", true)]
    [InlineData("\"exact phrase\"", true)]
    [InlineData("cats OR dogs", true)]
    [InlineData("zebra-striped horse", false)]
    [InlineData("1 primed variable", false)]
    public void Operators_mean_the_caller_is_being_precise(string prepared, bool precise)
    {
        LexicalQuery.UsesOperators(prepared).ShouldBe(precise);
    }
}
