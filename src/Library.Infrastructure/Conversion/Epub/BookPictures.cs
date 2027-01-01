using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Library.Core.Chunking;

namespace Library.Infrastructure.Conversion.Epub;

// Puts the pictures of a book into its assets folder, named by their content. pandoc used to do this with
// --extract-media, which made it read whatever a page pointed at; it now runs with --sandbox and reads nothing but
// the page, so the pictures are copied here and the page is given their new names.
internal sealed partial class BookPictures(string bookDirectory)
{
    public const string Folder = "assets";

    // One picture of this size is not a picture of a book; the unpacked size of the whole book is bounded elsewhere.
    public const long MaxBytes = 64 * 1024 * 1024;

    // What the web reader serves as a picture; anything else in a src is not one.
    private static readonly Dictionary<string, string> Extensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ["image/png"] = ".png", ["image/jpeg"] = ".jpg", ["image/jpg"] = ".jpg", ["image/gif"] = ".gif",
        ["image/svg+xml"] = ".svg", ["image/webp"] = ".webp", ["image/bmp"] = ".bmp",
    };

    // A page may name one picture a hundred thousand times; it is read once.
    private readonly Dictionary<string, string?> copied = new(StringComparer.Ordinal);
    private readonly HashSet<string> issued = new(StringComparer.Ordinal);

    // The link to a copy of the file, or null when its name does not say it is a picture or it is too large to be one.
    public string? Copy(string file)
    {
        file = Path.GetFullPath(file);
        if (copied.TryGetValue(file, out var known))
        {
            return known;
        }

        var extension = Path.GetExtension(file).ToLowerInvariant();
        if (extension == ".jpeg")
        {
            extension = ".jpg";
        }

        string? link = null;
        if (Extensions.ContainsValue(extension) && new FileInfo(file).Length is > 0 and <= MaxBytes)
        {
            using var stream = File.OpenRead(file);
            var target = Target(SHA256.HashData(stream), extension, out link);
            if (!File.Exists(target))
            {
                File.Copy(file, target);
            }
        }

        return copied[file] = link;
    }

    // Leaves in the text only pictures this book was given a file for. One that pandoc wrote as a data: address (the
    // page carried it that way, or it is an inline SVG drawing) becomes a file. Any other, with an empty source or
    // one the page rewriting did not reach, gives way to its description. Code is left as the book wrote it.
    public string Settle(string markdown)
    {
        if (!markdown.Contains("![", StringComparison.Ordinal))
        {
            return markdown;
        }

        var lines = markdown.Split('\n');
        var fence = default(MarkdownFence);
        for (var i = 0; i < lines.Length; i++)
        {
            if (!fence.Read(lines[i]) && !fence.IsOpen && lines[i].Contains("![", StringComparison.Ordinal))
            {
                lines[i] = OutsideCode(lines[i]);
            }
        }

        return string.Join('\n', lines);
    }

    private string OutsideCode(string line)
    {
        if (!line.Contains('`', StringComparison.Ordinal))
        {
            return Pictures(line);
        }

        var builder = new StringBuilder(line.Length);
        var from = 0;
        foreach (Match code in CodeSpan().Matches(line))
        {
            builder.Append(Pictures(line[from..code.Index])).Append(code.Value);
            from = code.Index + code.Length;
        }

        return builder.Append(Pictures(line[from..])).ToString();
    }

    // Read by hand: as one pattern, a line of pictures that are opened and never closed was read to its end once for
    // each of them.
    private string Pictures(string text)
    {
        var output = new StringBuilder();
        var written = 0;
        var at = 0;

        // Where an address ended that nothing closed: every picture opened before that place ends there as well.
        var unclosed = -1;
        var lastTitleEnd = text.LastIndexOf("\")", StringComparison.Ordinal);
        while ((at = text.IndexOf("![", at, StringComparison.Ordinal)) >= 0)
        {
            var opening = Opening().Match(text, at);
            var target = opening.Index + opening.Length;
            if (!opening.Success || target <= unclosed)
            {
                at += 2;
                continue;
            }

            var end = text.AsSpan(target).IndexOfAny(TargetEnd);
            end = end < 0 ? text.Length : target + end;
            var close = end;
            if (end < text.Length && text[end] != ')')
            {
                // A title, read up to the quote that closes the link: pandoc writes a quote inside a title as it is.
                var quote = end;
                while (quote < text.Length && char.IsWhiteSpace(text[quote]))
                {
                    quote++;
                }

                close = quote < lastTitleEnd && text[quote] == '"' ? text.IndexOf("\")", quote + 1, StringComparison.Ordinal) + 1 : text.Length;
            }

            if (close >= text.Length)
            {
                unclosed = end;
                at += 2;
                continue;
            }

            var alt = opening.Groups["alt"].Value;
            output.Append(text, written, at - written).Append(Link(text[target..end]) is { } link ? $"![{alt}]({link})" : alt);
            written = at = close + 1;
        }

        return written == 0 ? text : output.Append(text, written, text.Length - written).ToString();
    }

    private string? Link(string target)
    {
        // Not "anything under assets/": a page can write that itself, with ".." behind it.
        if (issued.Contains(target))
        {
            return target;
        }

        var data = DataAddress().Match(target);
        if (!data.Success || !Extensions.TryGetValue(data.Groups["type"].Value, out var extension))
        {
            return null;
        }

        try
        {
            var text = Uri.UnescapeDataString(data.Groups["data"].Value);
            var bytes = data.Groups["parameters"].Value.EndsWith(";base64", StringComparison.OrdinalIgnoreCase) ? Convert.FromBase64String(text) : Encoding.UTF8.GetBytes(text);
            if (bytes.Length == 0)
            {
                return null;
            }

            var path = Target(SHA256.HashData(bytes), extension, out var link);
            if (!File.Exists(path))
            {
                File.WriteAllBytes(path, bytes);
            }

            return link;
        }
        catch (FormatException)
        {
            return null;
        }
    }

    private string Target(byte[] hash, string extension, out string link)
    {
        var name = Convert.ToHexStringLower(hash.AsSpan(0, 20)) + extension;
        var folder = Path.Combine(bookDirectory, Folder);
        Directory.CreateDirectory(folder);
        link = $"{Folder}/{name}";
        issued.Add(link);
        return Path.Combine(folder, name);
    }

    private static readonly System.Buffers.SearchValues<char> TargetEnd = System.Buffers.SearchValues.Create(") \t\r\n\f\v\u00a0\u2028\u2029");

    [GeneratedRegex(@"\G!\[(?<alt>(?:\\.|[^\]\\]){0,2000})\]\(", RegexOptions.None, BookText.MatchTimeout)]
    private static partial Regex Opening();

    // A backtick pandoc escaped in prose opens no code.
    [GeneratedRegex(@"(?<![`\\])(?<ticks>`+)(?!`).*?(?<!`)\k<ticks>(?!`)", RegexOptions.None, BookText.MatchTimeout)]
    private static partial Regex CodeSpan();

    [GeneratedRegex(@"^data:(?<type>[^;,]+)(?<parameters>(?:;[^;,]+)*),(?<data>.*)$", RegexOptions.IgnoreCase | RegexOptions.Singleline, BookText.MatchTimeout)]
    private static partial Regex DataAddress();
}
