using Library.Core.Model;
using Library.Infrastructure.Conversion;

namespace Library.Infrastructure.Tests.Conversion;

public class ConversionWarningsTests
{
    private static ConvertedChapter Chapter(int ordinal, string title, int tokens, bool skip = false) => new(ordinal, title, $"{ordinal:00}.md", tokens, skip, null);

    private static readonly ConvertedChapter Front = Chapter(0, "Front matter", 4_000, skip: true);

    [Fact]
    public void An_ordinary_book_has_none_however_large_its_index()
    {
        ConversionWarnings.ForChapters([
            Front, Chapter(1, "1 Types", 9_000), Chapter(2, "2 Methods", 8_000), Chapter(3, "An Interlude", 700), Chapter(4, "3 Classes", 9_500),
            Chapter(5, "Appendix A Setup", 2_000), Chapter(6, "Index", 30_000, skip: true),
        ]).ShouldBeEmpty();
    }

    [Fact]
    public void A_book_that_does_not_begin_with_chapter_one_says_where_the_others_may_be()
    {
        ConversionWarnings.ForChapters([Front, Chapter(4, "4 Graphs", 9_000), Chapter(5, "5 Heaps", 9_000)])
            .ShouldBe(["The first numbered chapter is chapter 4. If the book has chapters 1 to 3, they are in the front matter, which is not searched."]);
        ConversionWarnings.ForChapters([Front, Chapter(2, "2 Graphs", 9_000), Chapter(3, "3 Heaps", 9_000)]).Single().ShouldStartWith("The first numbered chapter is chapter 2. If the book has a chapter 1,");

        // Chapters that lost their numeral stand before it: they are there, and nothing is said about the front matter.
        ConversionWarnings.ForChapters([Front, Chapter(1, "Starting", 9_000), Chapter(2, "Going On", 9_000), Chapter(3, "3 Heaps", 9_000)]).ShouldBeEmpty();
    }

    [Fact]
    public void A_chapter_number_that_is_missing_names_the_chapter_its_text_is_probably_in()
    {
        // The book goes on with 9, so "8 H" is chapter 8 and not a title that begins with a number.
        ConversionWarnings.ForChapters([Front, Chapter(1, "1 A", 9_000), Chapter(2, "2 B", 9_000), Chapter(4, "4 D", 9_000), Chapter(8, "8 H", 9_000), Chapter(9, "9 I", 9_000)]).ShouldBe([
            "Chapter 3 was not found between chapters 2 and 4; the text is probably at the end of chapter 2.",
            "Chapters 5 to 7 were not found between chapters 4 and 8; the text is probably at the end of chapter 4.",
        ]);

        ConversionWarnings.ForChapters([Front, Chapter(1, "1 A", 9_000), Chapter(2, "An Interlude", 9_000), Chapter(3, "3 C", 9_000), Chapter(4, "Notes", 500, skip: true), Chapter(5, "5 E", 9_000)]).ShouldBe([
            "Chapter 2 was not found between chapters 1 and 3; a chapter without a number stands between them and may be it.",
            "Chapter 4 was not found between chapters 3 and 5; the text is probably at the end of chapter 3.",
        ]);

        var many = Enumerable.Range(0, 6).Select(i => Chapter(1 + 2 * i, $"{1 + 2 * i} Odd", 9_000)).ToList();
        ConversionWarnings.ForChapters(many)[^1].ShouldBe("Chapter numbers are missing in 2 more places.");
    }

    [Fact]
    public void A_front_matter_that_is_much_of_the_book_may_hold_a_chapter()
    {
        ConversionWarnings.ForChapters([Chapter(0, "Front matter", 6_000, skip: true), Chapter(1, "1 A", 7_000), Chapter(2, "2 B", 7_000)])
            .ShouldBe(["The front matter is 30 % of the book (6,000 tokens) and is not searched; a chapter without a number may be inside it."]);
    }

    [Fact]
    public void A_book_with_nothing_or_one_thing_to_search_says_so()
    {
        ConversionWarnings.ForChapters([Chapter(1, "Contents", 500, skip: true), Chapter(2, "Index", 900, skip: true)])
            .ShouldBe(["Nothing in the book is searched: every chapter reads as front or back matter."]);
        ConversionWarnings.ForChapters([Chapter(1, "A Long Pamphlet", 60_000)]).ShouldBe(["No chapters were found: the text of the book is one chapter."]);
        ConversionWarnings.ForChapters([Chapter(1, "A Short Story", 6_000)]).ShouldBeEmpty();
    }

    [Fact]
    public void Chapters_with_almost_no_text_are_named_up_to_three()
    {
        var chapters = new List<ConvertedChapter> { Front };
        chapters.AddRange(Enumerable.Range(1, 5).Select(i => Chapter(i, $"{i} Stub", 40 + i)));
        chapters.Add(Chapter(6, "6 Real", 40_000));

        ConversionWarnings.ForChapters(chapters).ShouldBe([
            "Chapter 1 \"1 Stub\" has almost no text (41 tokens).",
            "Chapter 2 \"2 Stub\" has almost no text (42 tokens).",
            "Chapter 3 \"3 Stub\" has almost no text (43 tokens).",
            "2 more chapters have almost no text.",
        ]);
    }

    [Fact]
    public void A_book_converted_before_warnings_were_recorded_is_judged_by_its_chapters_and_a_later_one_by_its_own_list()
    {
        var chapters = new[] { Front, Chapter(2, "2 Graphs", 9_000), Chapter(3, "3 Heaps", 9_000) };
        var book = new BookMetadata("b", "B", ["A"], 2000, "en", null, "b.epub", "sha");

        ConversionWarnings.Of(new BookManifest(book, BookFormat.Epub, "pandoc 3", DateTimeOffset.UnixEpoch, chapters)).Count.ShouldBe(1);
        ConversionWarnings.Of(new BookManifest(book, BookFormat.Epub, "pandoc 3", DateTimeOffset.UnixEpoch, chapters, [])).ShouldBeEmpty();
        ConversionWarnings.Of(new BookManifest(book, BookFormat.Epub, "pandoc 3", DateTimeOffset.UnixEpoch, chapters, ["Said at the time."])).ShouldBe(["Said at the time."]);
    }

    [Fact]
    public void What_a_converter_knows_reads_as_a_sentence()
    {
        ConversionWarnings.TablesLost([(3, 2), (7, 1)]).ShouldBe("3 tables could not be kept as text; \"[TABLE]\" stands in their place in chapters 3, 7.");
        ConversionWarnings.TablesLost([(3, 1)]).ShouldBe("1 table could not be kept as text; \"[TABLE]\" stands in their place in chapter 3.");
        ConversionWarnings.MissingDocuments(1).ShouldBe("1 file of the book's reading order is not in the book; that text is missing from the conversion.");
        ConversionWarnings.MissingDocuments(4).ShouldStartWith("4 files of the book's reading order are not in the book");
    }

    [Fact]
    public void The_list_is_kept_in_book_json_and_a_manifest_without_one_still_reads()
    {
        var directory = Directory.CreateTempSubdirectory("warnings-test-").FullName;
        try
        {
            var book = new BookMetadata("b", "B", ["A"], 2000, "en", null, "b.epub", "sha");
            BookManifestFile.Write(directory, new BookManifest(book, BookFormat.Epub, "pandoc 3", DateTimeOffset.UnixEpoch, [Chapter(1, "1 A", 9_000)], ["One thing.", "Another."]));
            var path = Path.Combine(directory, BookManifestFile.FileName);

            BookManifestFile.Read(path).Warnings.ShouldBe(["One thing.", "Another."]);

            var json = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(path))!.AsObject();
            json.Remove("warnings").ShouldBeTrue();
            File.WriteAllText(path, json.ToJsonString());
            BookManifestFile.Read(path).Warnings.ShouldBeNull();
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }
}
