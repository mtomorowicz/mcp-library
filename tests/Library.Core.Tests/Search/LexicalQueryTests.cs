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
    [InlineData("x' = x - 1 primed variable", "primed variable")]
    [InlineData("docker run --rm -d image", "docker run rm image")]
    [InlineData("git commit -m message -C", "git commit message")]
    [InlineData("a -> b mapping", "mapping")]
    // Only exclusions: the words themselves are meant.
    [InlineData("-deadlock", "deadlock")]
    [InlineData("-deadlock -workers", "deadlock workers")]
    [InlineData("TLC \"-deadlock\" option", "TLC \"deadlock\" option")]
    [InlineData("\"TLC -deadlock\" option", "\"TLC deadlock\" option")]
    // One letter inside punctuation, or in lower case, is a variable; a capital or a digit is a name.
    [InlineData("what does []<>P mean", "what does mean")]
    [InlineData("WF_vars(Next) and <<a, b>>", "WF_vars Next and")]
    [InlineData("C programming", "C programming")]
    [InlineData("is C# like F#?", "is C# like F#")]
    [InlineData("c# generics and c++ templates", "c# generics and c++ templates")]
    [InlineData("Python 3.5 on .NET 4.8", "Python 3.5 on .NET 4.8")]
    [InlineData("猫 と 犬", "猫 と 犬")]
    [InlineData("Python 3 and plan B", "Python 3 and plan B")]
    [InlineData("□◇P ⇒ Spec", "Spec")]
    [InlineData("P(x) holds", "holds")]
    [InlineData("tuple <<a,b>> syntax", "tuple syntax")]
    [InlineData("the \"[]<>P\" formula", "the formula")]
    // A minus behind a bracket or another sign would be read as an exclusion too.
    [InlineData("TLC option (-deadlock)", "TLC option deadlock")]
    [InlineData("Len(s)-1 queue", "Len queue")]
    [InlineData("count(items)-offset pagination", "count items offset pagination")]
    [InlineData("abs(-x) magnitude", "abs magnitude")]
    [InlineData("e-mail and x-ray", "e-mail and x-ray")]
    [InlineData("k-means clustering", "k-means clustering")]
    [InlineData("A/B testing and I/O", "A/B testing and I/O")]
    [InlineData("Figure 3-1", "Figure 3-1")]
    [InlineData("2-SAT vs 3-SAT", "2-SAT vs 3-SAT")]
    [InlineData("\u03bb-calculus and \u03c0-calculus", "\u03bb-calculus and \u03c0-calculus")]
    [InlineData("C++17 features in v1.2.3", "C++17 features in v1.2.3")]
    [InlineData("top 5% of results", "top 5 of results")]
    [InlineData("(k-means) or \"k-means\" and \"I/O\"", "k-means or \"k-means\" and \"I/O\"")]
    [InlineData("the \"x' = x + 1\" action", "the \"x' x 1\" action")]
    [InlineData("zebra -k-means", "zebra -k-means")]
    [InlineData("n - 1 processes", "processes")]
    [InlineData("Plan B - a guide", "Plan B guide")]
    [InlineData("R - A Language and Environment", "R A Language and Environment")]
    [InlineData("a range 1..N of processes", "range 1..N of processes")]
    [InlineData("s[i+1] index of file(s)", "index of file")]
    // The order stays, and an excluded phrase stays one.
    [InlineData("zebra -\"painted overnight\"", "zebra -\"painted overnight\"")]
    [InlineData("zebra -stripes OR horse", "zebra -stripes OR horse")]
    [InlineData("-stripes zebra", "-stripes zebra")]
    [InlineData("print(\"hello world\") call", "print \"hello world\" call")]
    [InlineData("an \"unclosed quote", "an unclosed quote")]
    public void Keeps_the_words_and_drops_what_would_be_misread(string query, string expected)
    {
        LexicalQuery.Prepare(query).ShouldBe(expected);
    }

    [Theory]
    [InlineData("[]<>P")]
    [InlineData("x' = x + y")]
    [InlineData("/\\ \\/ ~> |->")]
    [InlineData("<<a, b>>")]
    [InlineData("<<a,b>>")]
    [InlineData("P(x)")]
    [InlineData("x - 1")]
    [InlineData("f(x)-g(y)")]
    [InlineData("\"[]<>P\"")]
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

    [Fact]
    public void Words_are_counted_the_way_the_database_counts_them()
    {
        // Forty tokens of a hundred words each were one query of four thousand terms.
        var row = string.Join(',', Enumerable.Range(1, 100).Select(i => $"w{i}"));
        var prepared = LexicalQuery.Prepare(string.Join(' ', Enumerable.Repeat(row, 40)))!;

        prepared.ShouldBe(string.Join(' ', Enumerable.Range(1, LexicalQuery.MaxWords).Select(i => $"w{i}")));

        // A phrase of thousands of words that are too long is read in one pass; read word by word it ran out of stack.
        var phrase = "\"" + string.Concat(Enumerable.Repeat(new string('a', 201) + "-", 100_000)) + " tail\"";
        LexicalQuery.Prepare(phrase + " after")!.Length.ShouldBeLessThan(8100);
        LexicalQuery.Prepare("\"" + string.Concat(Enumerable.Repeat(new string('a', 201) + "-", 30)) + "short word\"").ShouldBe("\"short word\"");

        // A number is a word as well, however long.
        LexicalQuery.Prepare(string.Join(' ', Enumerable.Repeat(new string('7', 1500), 4)) + " digits").ShouldBe("digits");
        LexicalQuery.Prepare("\"" + string.Join(' ', Enumerable.Range(1, 60).Select(i => $"w{i}")) + "\" tail")
            .ShouldBe("\"" + string.Join(' ', Enumerable.Range(1, LexicalQuery.MaxWords).Select(i => $"w{i}")) + "\"");
        LexicalQuery.Prepare(new string('a', 5000) + " word").ShouldBe("word");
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
