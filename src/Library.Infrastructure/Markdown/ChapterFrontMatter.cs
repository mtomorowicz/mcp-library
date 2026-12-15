using System.Globalization;
using System.Text;
using Library.Core.Model;
using YamlDotNet.Serialization;
using YamlDotNet.Serialization.NamingConventions;

namespace Library.Infrastructure.Markdown;

/// <summary>The YAML block at the top of every chapter file, written by the converter and read by the indexer.</summary>
public sealed record ChapterFrontMatter(string Book, int Chapter, string Title, int Tokens, bool SkipIndex, string? SourcePages)
{
    private static readonly ISerializer Serializer = new SerializerBuilder()
        .WithNamingConvention(UnderscoredNamingConvention.Instance)
        .ConfigureDefaultValuesHandling(DefaultValuesHandling.OmitNull | DefaultValuesHandling.OmitDefaults)
        .Build();

    private static readonly IDeserializer Deserializer = new DeserializerBuilder()
        .WithNamingConvention(UnderscoredNamingConvention.Instance)
        .IgnoreUnmatchedProperties()
        .Build();

    public static ChapterFrontMatter For(string bookSlug, ConvertedChapter chapter) =>
        new(bookSlug, chapter.Ordinal, chapter.Title, chapter.Tokens, chapter.SkipIndex, chapter.SourcePages);

    public string Render(string body)
    {
        var builder = new StringBuilder();
        builder.Append("---\n");
        builder.Append(Serializer.Serialize(new Dto(this)).Replace("\r\n", "\n", StringComparison.Ordinal));
        builder.Append("---\n\n");
        builder.Append(body);
        return builder.ToString();
    }

    /// <summary>Splits a chapter file into front matter and body; files without a block get null front matter.</summary>
    public static (ChapterFrontMatter? FrontMatter, string Body) Parse(string content)
    {
        var text = content.Replace("\r\n", "\n", StringComparison.Ordinal);
        if (!text.StartsWith("---\n", StringComparison.Ordinal))
        {
            return (null, text);
        }

        var end = text.IndexOf("\n---\n", 4, StringComparison.Ordinal);
        if (end < 0)
        {
            return (null, text);
        }

        var yaml = text[4..(end + 1)];
        var body = text[(end + 5)..].TrimStart('\n');
        var dto = Deserializer.Deserialize<Dto>(yaml);
        return (dto.ToRecord(), body);
    }

    private sealed class Dto
    {
        public Dto()
        {
        }

        public Dto(ChapterFrontMatter value)
        {
            Book = value.Book;
            Chapter = value.Chapter;
            Title = value.Title;
            Tokens = value.Tokens;
            SkipIndex = value.SkipIndex;
            SourcePages = value.SourcePages;
        }

        public string Book { get; set; } = "";

        public int Chapter { get; set; }

        public string Title { get; set; } = "";

        public int Tokens { get; set; }

        public bool SkipIndex { get; set; }

        public string? SourcePages { get; set; }

        public ChapterFrontMatter ToRecord() => new(Book, Chapter, Title, Tokens, SkipIndex, SourcePages);
    }
}

public static class ChapterFiles
{
    /// <summary>"03-core-components.md": zero-padded ordinal plus a short slug of the title.</summary>
    public static string NameFor(int ordinal, string title)
    {
        var slug = Conversion.Slugger.FromTitle(title);
        if (slug.Length > 40)
        {
            slug = slug[..40].TrimEnd('-');
        }

        return string.Create(CultureInfo.InvariantCulture, $"{ordinal:00}-{slug}.md");
    }
}
