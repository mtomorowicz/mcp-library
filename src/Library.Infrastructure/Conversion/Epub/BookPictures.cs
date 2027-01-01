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
                lines[i] = Pictures(lines[i]);
            }
        }

        return string.Join('\n', lines);
    }

    // One pass from left to right that takes a code span or a picture, whichever starts first: code keeps what looks
    // like a picture, and a title belongs to its picture even when it holds backticks. Read by hand: as patterns,
    // a line of pictures that are opened and never closed was read to its end once for each of them.
    private string Pictures(string text)
    {
        var output = new StringBuilder();
        var written = 0;
        var code = text.Contains('`', StringComparison.Ordinal) ? new CodeSpans(text) : null;

        // What a search that found nothing has already covered: the closing bracket of a description, the end of an
        // address that nothing closes, the last place a title can end.
        var (bracketFrom, bracket) = (-1, -1);
        var unclosed = -1;
        var lastTitleEnd = text.LastIndexOf("\")", StringComparison.Ordinal);
        for (var i = 0; i < text.Length;)
        {
            if (text[i] == '\\')
            {
                i += 2;
                continue;
            }

            if (text[i] == '`')
            {
                i = code!.End(i);
                continue;
            }

            if (text[i] != '!' || i + 1 >= text.Length || text[i + 1] != '[')
            {
                i++;
                continue;
            }

            if (bracketFrom < 0 || i + 2 > bracket)
            {
                (bracketFrom, bracket) = (i + 2, ClosingBracket(text, i + 2));
            }

            var target = bracket + 2;
            if (target > text.Length || text[bracket + 1] != '(' || target <= unclosed)
            {
                i += 2;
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
                i += 2;
                continue;
            }

            var alt = text[(i + 2)..bracket];
            output.Append(text, written, i - written).Append(Link(text[target..end]) is { } link ? $"![{alt}]({link})" : alt);
            written = i = close + 1;
        }

        return written == 0 ? text : output.Append(text, written, text.Length - written).ToString();
    }

    // The first bracket at or after this place that no backslash escapes; the end of the text when there is none.
    private static int ClosingBracket(string text, int from)
    {
        for (var at = text.IndexOf(']', from); at >= 0; at = text.IndexOf(']', at + 1))
        {
            var slashes = 0;
            while (at - slashes > from && text[at - slashes - 1] == '\\')
            {
                slashes++;
            }

            if (slashes % 2 == 0)
            {
                return at;
            }
        }

        return text.Length;
    }

    // The runs of backticks of a line. A run opens a code span when a later run has its length; looked up and not
    // searched for, so a line of runs that nothing closes is read once.
    private sealed class CodeSpans
    {
        private readonly List<(int Start, int Length)> runs = [];
        private readonly Dictionary<int, List<int>> byLength = [];

        public CodeSpans(string text)
        {
            for (var i = text.IndexOf('`', StringComparison.Ordinal); i >= 0; i = text.IndexOf('`', i))
            {
                var end = i;
                while (end < text.Length && text[end] == '`')
                {
                    end++;
                }

                if (!byLength.TryGetValue(end - i, out var same))
                {
                    byLength[end - i] = same = [];
                }

                same.Add(runs.Count);
                runs.Add((i, end - i));
                i = end;
                if (i >= text.Length)
                {
                    break;
                }
            }
        }

        // Where reading goes on from a backtick: behind the span it opens, or behind its run when nothing closes it.
        // The first backtick of a run may have been escaped; what is left of the run is what opens.
        public int End(int at)
        {
            var run = runs.BinarySearch((at, 0), Comparer<(int Start, int Length)>.Create((a, b) => a.Start.CompareTo(b.Start)));
            run = run >= 0 ? run : ~run - 1;
            var runEnd = runs[run].Start + runs[run].Length;
            if (!byLength.TryGetValue(runEnd - at, out var same))
            {
                return runEnd;
            }

            var next = same.BinarySearch(run + 1);
            next = next >= 0 ? next : ~next;
            return next < same.Count ? runs[same[next]].Start + runs[same[next]].Length : runEnd;
        }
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

    [GeneratedRegex(@"^data:(?<type>[^;,]+)(?<parameters>(?:;[^;,]+)*),(?<data>.*)$", RegexOptions.IgnoreCase | RegexOptions.Singleline, BookText.MatchTimeout)]
    private static partial Regex DataAddress();
}
