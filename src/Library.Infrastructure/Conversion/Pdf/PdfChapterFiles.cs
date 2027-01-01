using Library.Core.Abstractions;
using Library.Core.Model;
using Library.Infrastructure.Markdown;

namespace Library.Infrastructure.Conversion.Pdf;

/// <summary>From marker's Markdown to the chapter files of a book: the one way, for a conversion and for <c>resplit</c>.</summary>
internal static class PdfChapterFiles
{
    public const string MarkerMarkdown = "_marker.md";
    public const string MarkerMeta = "_marker_meta.json";
    public const string Assets = "assets";

    public static List<(ConvertedChapter Chapter, string Content)> Cut(string slug, string markerMarkdown, ITokenCounter tokens)
    {
        var markdown = MarkerOutput.RewriteImageLinks(markerMarkdown, Assets);
        var files = new List<(ConvertedChapter, string)>();
        foreach (var chapter in PdfChapterSplitter.Split(MarkerOutput.Clean(MarkerOutput.ReadLines(markdown))))
        {
            var body = MarkdownNormaliser.EnsureTitleHeading(MarkdownNormaliser.Normalise(chapter.Markdown), chapter.Title);
            var converted = new ConvertedChapter(
                chapter.Ordinal, chapter.Title, ChapterFiles.NameFor(chapter.Ordinal, chapter.Title), tokens.Count(body), chapter.SkipIndex, chapter.SourcePages.Length > 0 ? chapter.SourcePages : null);
            files.Add((converted, ChapterFrontMatter.For(slug, converted).Render(body)));
        }

        return files;
    }

    /// <param name="languageUndecided">The language that was assumed because the text did not tell; null when it did.</param>
    public static List<string> Warnings(IReadOnlyList<ConvertedChapter> chapters, string? languageUndecided)
    {
        var warnings = new List<string>();
        if (languageUndecided is not null)
        {
            warnings.Add(ConversionWarnings.LanguageUndecided(languageUndecided));
        }

        if (chapters.Count(c => !c.SkipIndex) > 1 && ChapterNumbers.Of(chapters.Select(c => c.Title).ToList()).All(n => n is null))
        {
            warnings.Add(ConversionWarnings.NoChapterNumbers);
        }

        warnings.AddRange(ConversionWarnings.ForChapters(chapters));
        return warnings;
    }
}
