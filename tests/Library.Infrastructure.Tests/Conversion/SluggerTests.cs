using Library.Infrastructure.Conversion;

namespace Library.Infrastructure.Tests.Conversion;

public sealed class SluggerTests
{
    [Theory]
    [InlineData("AI-Powered Developer: Build software with ChatGPT and Copilot", "ai-powered-developer")]
    [InlineData("AI Agents in Action, Second Edition", "ai-agents-in-action-second-edition")]
    [InlineData("Alice's Adventures in Wonderland", "alice-s-adventures-in-wonderland")]
    [InlineData("Uczenie maszynowe: Wprowadzenie", "uczenie-maszynowe")]
    [InlineData("  ---  ", "untitled")]
    [InlineData("C# in Depth, Fourth Edition", "c-sharp-in-depth-fourth-edition")]
    [InlineData("Programming F#", "programming-f-sharp")]
    [InlineData("Effective Modern C++", "effective-modern-c-plus-plus")]
    [InlineData("Issue #4 of the C programming journal", "issue-4-of-the-c-programming-journal")]
    [InlineData("X: A very long subtitle that should be used because the main title is too short", "x-a-very-long-subtitle-that-should-be-used-because-the-main")]
    public void Builds_kebab_case_from_the_main_title(string title, string expected)
    {
        Slugger.FromTitle(title).ShouldBe(expected);
    }

    [Fact]
    public void Unique_reuses_the_slug_for_the_same_source_and_suffixes_a_different_one()
    {
        var root = Directory.CreateTempSubdirectory("slugger-").FullName;
        try
        {
            Slugger.Unique(root, "Same Book", "sha-a").ShouldBe("same-book");

            Directory.CreateDirectory(Path.Combine(root, "same-book"));
            File.WriteAllText(Path.Combine(root, "same-book", "book.json"), """{"book":{"slug":"same-book","title":"Same Book","authors":[],"language":"en","source_file":"a.epub","source_sha256":"sha-a"},"format":"epub","converter":"x","converted_at":"2026-01-01T00:00:00+00:00","chapters":[]}""");

            Slugger.Unique(root, "Same Book", "sha-a").ShouldBe("same-book");
            Slugger.Unique(root, "Same Book", "sha-b").ShouldBe("same-book-2");
            Slugger.Unique(root, "Same Book", "sha-b", new HashSet<string> { "same-book-2", "same-book-3" }).ShouldBe("same-book-4");
            Slugger.Unique(root, "Same Book", "sha-a", new HashSet<string> { "same-book" }).ShouldBe("same-book-2");

            // A folder without a manifest is what a failed run left; one whose manifest cannot be read is a book.
            Directory.CreateDirectory(Path.Combine(root, "left-over"));
            Slugger.Unique(root, "Left Over", "sha-c").ShouldBe("left-over");
            Directory.CreateDirectory(Path.Combine(root, "edited-by-hand"));
            File.WriteAllText(Path.Combine(root, "edited-by-hand", "book.json"), "{ \"book\": { \"title\": \"Edited by Hand\", }");
            Slugger.Unique(root, "Edited by Hand", "sha-d").ShouldBe("edited-by-hand-2");
            Directory.CreateDirectory(Path.Combine(root, "emptied"));
            File.WriteAllText(Path.Combine(root, "emptied", "book.json"), "{}");
            Slugger.Unique(root, "Emptied", "sha-e").ShouldBe("emptied-2");
            File.WriteAllText(Path.Combine(root, "emptied", "book.json"), "{ \"book\": {} }");
            Slugger.Unique(root, "Emptied", "sha-e").ShouldBe("emptied-2");
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }
}
