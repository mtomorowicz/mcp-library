using Library.Core.Search;

namespace Library.Core.Tests.Search;

public class CitationTests
{
    [Theory]
    [InlineData(6, "6 Interfaces", "C# in Depth › 6 Interfaces › Default methods › Diamonds", "C# in Depth, ch. 6 › Default methods › Diamonds")]
    [InlineData(6, "6 Interfaces", "C# in Depth › 6 Interfaces", "C# in Depth, ch. 6")]
    [InlineData(null, "Appendix A Setup", "C# in Depth › Appendix A Setup › Tools", "C# in Depth, Appendix A Setup › Tools")]
    [InlineData(null, "Interlude", "C# in Depth › Interlude", "C# in Depth, Interlude")]
    // A heading path that does not start the usual way is kept whole rather than cut at a guess.
    [InlineData(3, "3 Types", "Another heading › Deeper", "C# in Depth, ch. 3 › Another heading › Deeper")]
    [InlineData(3, "3 Types", "C# in Depth › 3 Types and more › Deeper", "C# in Depth, ch. 3 › 3 Types and more › Deeper")]
    [InlineData(3, "3 Types", "", "C# in Depth, ch. 3")]
    public void A_passage_is_cited_by_the_number_the_book_gives_the_chapter_or_by_its_title(int? number, string chapterTitle, string headingPath, string expected)
    {
        Citation.Of("C# in Depth", number, chapterTitle, headingPath).ShouldBe(expected);
    }

    [Fact]
    public void A_chapter_without_a_number_is_named_by_its_title()
    {
        Citation.Chapter(12, "12 Closing").ShouldBe("ch. 12");
        Citation.Chapter(null, "Appendix B Answers").ShouldBe("Appendix B Answers");
    }
}
