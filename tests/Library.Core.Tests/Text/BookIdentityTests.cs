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

        var pdf = BookIdentity.FromAll("Inside AI", ["Akli Adjaoute"], ["9781633436671", "9781633430402"]);
        var epub = BookIdentity.From("Inside AI: Over 60 years of research", ["Dr. Akli Adjaoute"], "978-1-63343-040-2");
        pdf.IsSameBookAs(epub).ShouldBeTrue();
        BookIdentity.From("Some Book", ["A. Writer"], "9781633436671").IsSameBookAs(BookIdentity.From("Another Book", ["B. Writer"], "9781617298745")).ShouldBeFalse();
        // Different numbers alone do not separate two copies: a PDF may list only its print ISBN.
        BookIdentity.From("Same Book", ["A. Writer"], "9781633436671").IsSameBookAs(BookIdentity.From("Same Book", ["A. Writer"], "9781617298745")).ShouldBeTrue();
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
    public void Titles_in_other_scripts_are_compared_by_their_letters()
    {
        var war = BookIdentity.From("Война и мир", ["Лев Толстой"], null);
        var crime = BookIdentity.From("Преступление и наказание", ["Фёдор Достоевский"], null);

        war.IsSameBookAs(crime).ShouldBeFalse();
        war.IsSameBookAs(BookIdentity.From("ВОЙНА И МИР", ["Лев Толстой"], null)).ShouldBeTrue();
        BookIdentity.From("深入理解计算机系统", [], null).IsSameBookAs(BookIdentity.From("算法导论", [], null)).ShouldBeFalse();
        BookIdentity.Normalise("Война и мир!").ShouldBe("война и мир");
        BookIdentity.Normalise("Zażółć gęślą").ShouldBe("zazolc gesla");
        BookIdentity.From("???", [], null).IsSameBookAs(BookIdentity.From("!!!", [], null)).ShouldBeFalse();
    }

    [Theory]
    [InlineData("C# 10 in a Nutshell", "C# 12 in a Nutshell", false)]
    [InlineData("The Art of Computer Programming, Volume 1", "The Art of Computer Programming, Volume 2", false)]
    [InlineData("The Art of Computer Programming, Volume II", "The Art of Computer Programming, Volume III", false)]
    [InlineData("Designing Data-Intensive Applications, Second Edition", "Designing Data-Intensive Applications, Third Edition", false)]
    [InlineData("Designing Data-Intensive Applications, 2nd Edition", "Designing Data-Intensive Applications, Second Edition", true)]
    [InlineData("C# 12 in a Nutshell", "C# 12 In A Nutshell", true)]
    [InlineData("Learning Python 3", "Learning Python", false)]
    public void Titles_that_differ_in_a_number_are_different_books(string first, string second, bool same)
    {
        BookIdentity.From(first, ["A. Writer"], null).IsSameBookAs(BookIdentity.From(second, ["A. Writer"], null)).ShouldBe(same);
    }

    [Fact]
    public void A_number_in_the_subtitle_of_one_side_does_not_separate_two_copies()
    {
        BookIdentity.From("Inside AI", ["Akli Adjaoute"], null).IsSameBookAs(BookIdentity.From("Inside AI: Over 60 years of research", ["Akli Adjaoute"], null)).ShouldBeTrue();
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
    [InlineData("Martin, Robert C.", new[] { "Martin, Robert C" })]
    [InlineData("Knuth, Donald E. and Graham, Ronald L.", new[] { "Knuth, Donald E", "Graham, Ronald L" })]
    [InlineData("Robert C. Martin, Micah Martin", new[] { "Robert C. Martin", "Micah Martin" })]
    [InlineData("Ann Author; Bob Builder & Cy Coder", new[] { "Ann Author", "Bob Builder", "Cy Coder" })]
    [InlineData("Chris Minnick", new[] { "Chris Minnick" })]
    [InlineData("  ", new string[0])]
    public void Author_fields_split_into_names(string field, string[] expected)
    {
        AuthorNames.Split(field).ShouldBe(expected);
    }

    [Fact]
    public void Isbns_are_found_in_copyright_text_and_normalised_to_thirteen_digits()
    {
        const string page = """
            Copyright 2031 by Ada Fixture. Published simultaneously in Canada.
            ISBN 979-8-9900000-0-1 (paperback); ISBN 978-1-394-37314-7 (ePDF)
            ISBN-10: 9-9000-0000-5 (ebook)  Library of Congress 2031900123
            Set in 10/12 pt, 978 pages, order 9781234567890 is not a book (bad check digit) and 1234567890 has no label.
            """;

        Isbn.FindAll(page).ShouldBe(["9798990000001", "9781394373147", "9789900000006"]);
        Isbn.FindAll("nothing here 2031 or 1000000").ShouldBeEmpty();
    }

    [Theory]
    // A shared beginning is not a shared title.
    [InlineData("Programming Rust", "Programming Ruby", false)]
    [InlineData("Learning SQL", "Learning MySQL", false)]
    [InlineData("Head First Java", "Head First JavaScript", false)]
    [InlineData("Thinking in Java", "Thinking in C++", false)]
    [InlineData("C How to Program", "C++ How to Program", false)]
    [InlineData("C# in Depth", "C++ in Depth", false)]
    [InlineData("A PlusCal User's Manual: C-Syntax Version 1.8", "A PlusCal User's Manual: P-Syntax Version 1.8", false)]
    [InlineData("Practical TLA+", "Practical TLC", false)]
    // The same title written another way.
    [InlineData("Practical TLA+: Planning Driven Development", "Practical TLA+ - Planning Driven Development", true)]
    [InlineData("Specifying Systems", "SPECIFYING SYSTEMS", true)]
    [InlineData("The Pragmatic Programer", "The Pragmatic Programmer", true)]
    [InlineData("Designing for Developers", "Designing for Developer", true)]
    [InlineData("Search and Retrieval in Practice", "Search & Retrieval in Practice", true)]
    [InlineData("Principles of Colour", "Principles of Color", true)]
    [InlineData("Pro Angular", "Pro AngularJS", false)]
    [InlineData("Introduction to Algorithms", "Introduction to Algorithmics", false)]
    [InlineData("Statistics for Machine Learning", "Statistical Machine Learning", false)]
    [InlineData("C# in Depth, 4th Edition", "C# in Depth, Fourth Edition", true)]
    [InlineData("Practical TLA+", "Practical TLA +", true)]
    [InlineData("Practical TLA+", "Practical TLA", true)]
    [InlineData("Specifying Systems: The TLA+ Language and Tools", "Specifying Systems: The TLA Language and Tools", true)]
    // One copy carries more of the subtitle than the other.
    [InlineData("Software Architecture: The Hard Parts", "Software Architecture: The Hard Parts: Modern Trade-Off Analyses for Distributed Architectures", true)]
    [InlineData("Reinforcement Learning: An Introduction", "Reinforcement Learning: An Introduction (Adaptive Computation and Machine Learning)", true)]
    [InlineData("Kubernetes: Up and Running", "Kubernetes: Up & Running: Dive into the Future of Infrastructure", true)]
    [InlineData("Kubernetes: Up and Running", "Kubernetes: Patterns", false)]
    [InlineData("The Art of Programming: Volume 1", "The Art of Programming: Volume 2", false)]
    // An edition or a volume that only one of them names.
    [InlineData("Model Checking", "Model Checking: Second Edition", false)]
    [InlineData("Clean Code: A Handbook of Agile Software Craftsmanship", "Clean Code: A Handbook of Agile Software Craftsmanship, Second Edition", false)]
    [InlineData("Structure and Interpretation of Computer Programs", "Structure and Interpretation of Computer Programs: JavaScript Edition", false)]
    [InlineData("The Art of Programming", "The Art of Programming: Volume 2", false)]
    [InlineData("Clean Code: A Handbook of Agile Software Craftsmanship", "Clean Code: A Handbook of Agile Software Craftsmanship, 2nd ed.", false)]
    // Words that differ where they begin are other words; a slip further in is a slip.
    [InlineData("The Reasoned Schemer", "The Seasoned Schemer", false)]
    [InlineData("Learning Python Programming", "Learning Cython Programming", false)]
    [InlineData("Learning React", "Learning Preact", false)]
    [InlineData("Learning MySQL", "Learning MSSQL", false)]
    [InlineData("Specifying Systems", "Specifying Sytsems", true)]
    [InlineData("C\u266f in Depth", "C# in Depth", true)]
    public void Two_titles_are_one_book_only_when_their_words_are(string first, string second, bool same)
    {
        BookIdentity.From(first, ["A. Writer"], null).IsSameBookAs(BookIdentity.From(second, ["A. Writer"], null)).ShouldBe(same);
        BookIdentity.From(second, [], null).IsSameBookAs(BookIdentity.From(first, [], null)).ShouldBe(same);
    }

    [Fact]
    public void Normalisation_drops_accents_punctuation_and_case()
    {
        BookIdentity.Normalise("  Déjà-Vu: The  Book! ").ShouldBe("deja vu the book");
        BookIdentity.Normalise("C++ & C#: TLA+ + more #1").ShouldBe("c++ c# tla more 1");
    }
}
