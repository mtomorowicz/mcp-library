namespace Library.Core.Tests.Chunking;

internal static class Fixtures
{
    public static string Root { get; } = Locate();

    public static IEnumerable<(string Book, string File, string Markdown)> Chapters()
    {
        foreach (var book in Directory.GetDirectories(Path.Combine(Root, "md")))
        {
            foreach (var file in Directory.GetFiles(book, "*.md").Order(StringComparer.Ordinal))
            {
                yield return (Path.GetFileName(book), Path.GetFileName(file), StripFrontMatter(File.ReadAllText(file)));
            }
        }
    }

    public static string StripFrontMatter(string content)
    {
        var text = content.Replace("\r\n", "\n", StringComparison.Ordinal);
        if (!text.StartsWith("---\n", StringComparison.Ordinal))
        {
            return text;
        }

        var end = text.IndexOf("\n---\n", 4, StringComparison.Ordinal);
        return end < 0 ? text : text[(end + 5)..].TrimStart('\n');
    }

    private static string Locate()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null)
        {
            var candidate = Path.Combine(directory.FullName, "tests", "fixtures");
            if (Directory.Exists(candidate))
            {
                return candidate;
            }

            directory = directory.Parent;
        }

        throw new DirectoryNotFoundException("tests/fixtures not found above " + AppContext.BaseDirectory);
    }
}
