using Library.Core.Text;

namespace Library.Core.Tests.Text;

public sealed class BookIdentityTests
{
    [Theory]
    [InlineData("martha", "marhta", 0.961)]
    [InlineData("inside ai", "inside ai", 1.0)]
    [InlineData("abc", "xyz", 0.0)]
    [InlineData("", "", 1.0)]
    public void Jaro_winkler_matches_the_reference_values(string a, string b, double expected)
    {
        JaroWinkler.Similarity(a, b).ShouldBe(expected, 0.001);
    }

    [Fact]
    public void Same_isbn_decides_and_isbn_10_is_converted_to_13()
    {
        Isbn.ToIsbn13("0-306-40615-2").ShouldBe("9780306406157");
        Isbn.ToIsbn13("978-0-306-40615-7").ShouldBe("9780306406157");
        Isbn.ToIsbn13("urn:uuid:1234").ShouldBeNull();

        var pdf = BookIdentity.From("Inside AI", ["Akli Adjaoute"], "9781633436671");
        var epub = BookIdentity.From("Inside AI: Over 60 years of research", ["Dr. Akli Adjaoute"], "978-1-63343-667-1");
        pdf.IsSameBookAs(epub).ShouldBeTrue();
        pdf.IsSameBookAs(epub with { Isbn13 = "9781617298745" }).ShouldBeFalse();
    }

    [Fact]
    public void Without_isbn_the_title_and_first_author_must_both_be_near_identical()
    {
        var shelf = BookIdentity.From("Inside AI", ["Akli Adjaoute"], null);

        shelf.IsSameBookAs(BookIdentity.From("Inside AI", ["Akli Adjaoute"], null)).ShouldBeTrue();
        shelf.IsSameBookAs(BookIdentity.From("Inside AI", ["Adjaoute, Akli"], null)).ShouldBeTrue();
        shelf.IsSameBookAs(BookIdentity.From("INSIDE A.I.", ["Akli Adjaoute"], null)).ShouldBeTrue();
        shelf.IsSameBookAs(BookIdentity.From("Inside AI Agents", ["Akli Adjaoute"], null)).ShouldBeFalse();
        shelf.IsSameBookAs(BookIdentity.From("Inside AI", ["Someone Else"], null)).ShouldBeFalse();
        shelf.IsSameBookAs(BookIdentity.From("Inside AI", [], null)).ShouldBeFalse();
        BookIdentity.From("Generative AI in Action", [], null).IsSameBookAs(BookIdentity.From("Generative AI in action", [], null)).ShouldBeTrue();
        BookIdentity.From("AI Agents in Action", ["Micheal Lanham"], null).IsSameBookAs(BookIdentity.From("AI Agents in Action, Second Edition", ["Micheal Lanham"], null)).ShouldBeFalse();
    }

    [Fact]
    public void A_subtitle_on_one_side_only_still_matches_when_the_author_does()
    {
        var epub = BookIdentity.From("Age of Invisible Machines", ["Robb Wilson", "Josh Tyson"], null);
        var pdf = BookIdentity.From("Age of Invisible Machines: A guide to orchestrating AI agents", AuthorNames.Split("Robb Wilson with Josh Tyson"), null);

        epub.IsSameBookAs(pdf).ShouldBeTrue();
        epub.IsSameBookAs(pdf with { FirstAuthor = "Someone Else" }).ShouldBeFalse();
        epub.IsSameBookAs(pdf with { FirstAuthor = null }).ShouldBeFalse();
    }

    [Theory]
    [InlineData("Robb Wilson with Josh Tyson", new[] { "Robb Wilson", "Josh Tyson" })]
    [InlineData("Ann Author, Bob Builder and Cy Coder", new[] { "Ann Author", "Bob Builder", "Cy Coder" })]
    [InlineData("Carroll, Lewis", new[] { "Carroll, Lewis" })]
    [InlineData("Chris Minnick", new[] { "Chris Minnick" })]
    [InlineData("  ", new string[0])]
    public void Author_fields_split_into_names(string field, string[] expected)
    {
        AuthorNames.Split(field).ShouldBe(expected);
    }

    [Fact]
    public void Normalisation_drops_accents_punctuation_and_case()
    {
        BookIdentity.Normalise("  Déjà-Vu: The  Book! ").ShouldBe("deja vu the book");
    }
}
