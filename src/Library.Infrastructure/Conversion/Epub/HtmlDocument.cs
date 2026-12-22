using System.Net;
using System.Text;
using System.Text.RegularExpressions;

namespace Library.Infrastructure.Conversion.Epub;

/// <summary>What the converter needs from a content document without parsing it: its text and its first heading.</summary>
public static partial class HtmlDocument
{
    static HtmlDocument() => Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);

    /// <summary>
    /// EPUB requires UTF-8 or UTF-16, but older files declare windows-1252 or ISO-8859-1 and mean it. The text is
    /// decoded as declared and the declaration rewritten, because the document is saved again as UTF-8 for pandoc.
    /// </summary>
    public static string Decode(byte[] bytes)
    {
        if (bytes.AsSpan().StartsWith(Encoding.UTF8.Preamble) || bytes.AsSpan().StartsWith(Encoding.Unicode.Preamble) || bytes.AsSpan().StartsWith(Encoding.BigEndianUnicode.Preamble))
        {
            using var reader = new StreamReader(new MemoryStream(bytes), detectEncodingFromByteOrderMarks: true);
            return reader.ReadToEnd();
        }

        var declared = Declared().Match(Encoding.Latin1.GetString(bytes.AsSpan(0, Math.Min(bytes.Length, 2048))));
        if (declared.Success && !declared.Groups["name"].Value.Equals("utf-8", StringComparison.OrdinalIgnoreCase))
        {
            try
            {
                var text = Encoding.GetEncoding(declared.Groups["name"].Value).GetString(bytes);
                return Declared().Replace(text, m => m.Value.Replace(m.Groups["name"].Value, "utf-8", StringComparison.Ordinal), 2);
            }
            catch (ArgumentException)
            {
                // An encoding name nobody knows: UTF-8 is the best guess left.
            }
        }

        return Encoding.UTF8.GetString(bytes);
    }

    /// <summary>The text of the first h1, h2 or h3, for a book whose table of contents names no chapter.</summary>
    public static string? FirstHeading(string html)
    {
        foreach (Match match in Heading().Matches(html))
        {
            var text = WebUtility.HtmlDecode(Tag().Replace(match.Groups["inner"].Value, " "));
            text = string.Join(' ', text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
            if (text.Length > 0)
            {
                return text;
            }
        }

        return null;
    }

    /// <summary>
    /// Empties every <c>src</c> that is not a file of the book or an inline <c>data:</c> image. pandoc fetches what
    /// an <c>img</c> or an <c>iframe</c> points at, so a book could make the converter call any address, and read
    /// any file the converter can. With an empty source pandoc puts the image's description in its place.
    /// </summary>
    /// <param name="insideBook">Whether a path, relative to the document, is a file of the book.</param>
    public static string LocalSourcesOnly(string html, Func<string, bool> insideBook) =>
        Element().Replace(html, tag => Source().Replace(tag.Value, source =>
        {
            var value = source.Groups["value"];
            return IsLocal(value.Value, insideBook) ? source.Value : string.Concat(source.Value.AsSpan(0, value.Index - source.Index), source.Value.AsSpan(value.Index - source.Index + value.Length));
        }));

    private static bool IsLocal(string value, Func<string, bool> insideBook)
    {
        var source = WebUtility.HtmlDecode(value).Trim();
        if (source.Length == 0 || source.StartsWith("data:", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        // A scheme, a host without one ("//host/x"), or a path from the root of the disk.
        if (source[0] is '/' or '\\' || Scheme().IsMatch(source))
        {
            return false;
        }

        try
        {
            return insideBook(Uri.UnescapeDataString(source.Split('#', '?')[0]));
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return false;
        }
    }

    [GeneratedRegex(@"<[A-Za-z][^\s<>]*(?:\s(?:""[^""]*""|'[^']*'|[^<>""'])*)?>")]
    private static partial Regex Element();

    [GeneratedRegex(@"(?<![\w:-])src\s*=\s*(?:""(?<value>[^""]*)""|'(?<value>[^']*)'|(?<value>[^\s""'<>]+))", RegexOptions.IgnoreCase)]
    private static partial Regex Source();

    [GeneratedRegex(@"^[A-Za-z][A-Za-z0-9+.-]*:")]
    private static partial Regex Scheme();

    [GeneratedRegex(@"(?:encoding\s*=\s*[""']|charset\s*=\s*[""']?)(?<name>[A-Za-z0-9._-]+)", RegexOptions.IgnoreCase)]
    private static partial Regex Declared();

    [GeneratedRegex(@"<h(?<level>[1-3])\b[^>]*>(?<inner>.*?)</h\k<level>\s*>", RegexOptions.IgnoreCase | RegexOptions.Singleline)]
    private static partial Regex Heading();

    [GeneratedRegex(@"<[^>]+>")]
    private static partial Regex Tag();
}
