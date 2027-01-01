using Library.Infrastructure.Conversion;

namespace Library.Infrastructure.Tests.Conversion;

public class ChapterNumbersTests
{
    [Fact]
    public void The_number_is_the_one_in_the_title_whatever_the_chapter_s_place_in_the_book()
    {
        // The unnumbered chapter takes ordinal 3, so "3 Classes" is stored as chapter 4 and still cited as chapter 3.
        ChapterNumbers.Of(["Front matter", "1 Types", "2 Methods", "An Interlude", "3 Classes", "Chapter 4: Records", "Appendix A Setup", "Index"])
            .ShouldBe([null, 1, 2, null, 3, 4, null, null]);
    }

    [Fact]
    public void A_number_that_does_not_rise_is_part_of_a_title()
    {
        ChapterNumbers.Of(["11 Graphs", "12 Heaps", "3 Ways to Go Wrong", "1 More Thing", "13 Tries"]).ShouldBe([11, 12, null, null, 13]);
    }

    [Fact]
    public void A_number_far_above_the_last_counts_only_when_the_book_goes_on_from_it()
    {
        ChapterNumbers.Of(["Chapter 1", "Chapter 2", "24 Hours Later", "Chapter 3", "Chapter 4"]).ShouldBe([1, 2, null, 3, 4]);
        ChapterNumbers.Of(["1 Basics", "2 TLS", "X.509 Certificates", "3 Keys"]).ShouldBe([1, 2, null, 3]);
        ChapterNumbers.Of(["Opening", "100 Years of Solitude", "Closing"]).ShouldBe([null, null, null]);

        // Chapters 3 to 6 are missing, and the book goes on with 8: 7 is a chapter number. One missing chapter needs no such proof.
        ChapterNumbers.Of(["1 A", "2 B", "7 G", "8 H"]).ShouldBe([1, 2, 7, 8]);
        ChapterNumbers.Of(["1 A", "3 C", "An Afterword"]).ShouldBe([1, 3, null]);
    }

    [Fact]
    public void Roman_and_spelled_chapters_count_and_a_book_may_start_late()
    {
        ChapterNumbers.Of(["CHAPTER I. Down the Rabbit-Hole", "CHAPTER II. The Pool of Tears", "THE FULL PROJECT GUTENBERG™ LICENSE"]).ShouldBe([1, 2, null]);
        ChapterNumbers.Of(["4 Volume two begins", "5 And goes on"]).ShouldBe([4, 5]);
        ChapterNumbers.Of(["Section 1. Of the Nature of Flatland", "Part 2 The input"]).ShouldBe([null, null]);
        ChapterNumbers.Of([]).ShouldBeEmpty();
    }
}
