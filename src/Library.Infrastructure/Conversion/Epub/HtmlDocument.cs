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
    /// Leaves in every <c>src</c> only what the book itself carries. A picture of the book gets the address
    /// <paramref name="picture"/> gives it, an inline <c>data:</c> address stays, and every other source is emptied:
    /// one outside the book, and one that is not the source of an <c>img</c>. pandoc is run so that it reads nothing
    /// but the page; this is what makes the pictures it can no longer fetch appear in the text all the same, and
    /// with an empty source it writes the picture's description. A <c>base</c> element goes as well: pandoc would
    /// put its address in front of every link and every picture.
    /// </summary>
    /// <param name="picture">The new address of a file of the book, given its path relative to the document; null when it is no picture of the book.</param>
    public static string OwnSources(string html, Func<string, string?> picture) =>
        Element().Replace(Base().Replace(html, ""), tag => Source().Replace(tag.Value, source =>
        {
            var value = source.Groups["value"];
            var kept = Kept(value.Value, ImageTag().IsMatch(tag.Value) ? picture : _ => null);
            return kept == value.Value ? source.Value : string.Concat(source.Value.AsSpan(0, value.Index - source.Index), kept, source.Value.AsSpan(value.Index - source.Index + value.Length));
        }));

    private static string Kept(string value, Func<string, string?> picture)
    {
        var source = WebUtility.HtmlDecode(value).Trim();
        if (source.Length == 0 || source.StartsWith("data:", StringComparison.OrdinalIgnoreCase))
        {
            return value;
        }

        // A scheme, a host without one ("//host/x"), or a path from the root of the disk.
        if (source[0] is '/' or '\\' || Scheme().IsMatch(source))
        {
            return "";
        }

        try
        {
            return picture(Uri.UnescapeDataString(source.Split('#', '?')[0])) ?? "";
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException or IOException or UnauthorizedAccessException)
        {
            return "";
        }
    }

    [GeneratedRegex(@"^<img[\s/>]", RegexOptions.IgnoreCase)]
    private static partial Regex ImageTag();

    [GeneratedRegex(@"<base\b[^<>]*>", RegexOptions.IgnoreCase)]
    private static partial Regex Base();

    [GeneratedRegex(@"<[A-Za-z][^\s<>]*(?:\s(?:""[^""]*""|'[^']*'|[^<>""'])*)?>")]
    private static partial Regex Element();

    [GeneratedRegex(@"(?<![\w:-])src\s*=\s*(?:""(?<value>[^""]*)""|'(?<value>[^']*)'|(?<value>[^\s""'<>]+))", RegexOptions.IgnoreCase)]
    private static partial Regex Source();

    [GeneratedRegex(@"^[A-Za-z][A-Za-z0-9+.-]*:")]
    private static partial Regex Scheme();

    [GeneratedRegex(@"(?:encoding\s*=\s*[""']|charset\s*=\s*[""']?)(?<name>[A-Za-z0-9._-]+)", RegexOptions.IgnoreCase)]
    private static partial Regex Declared();

    // Bounded: a heading that is never closed would otherwise be followed to the end of the document, once per heading.
    [GeneratedRegex(@"<h(?<level>[1-3])\b[^<>]*>(?<inner>.{0,2000}?)</h\k<level>\s*>", RegexOptions.IgnoreCase | RegexOptions.Singleline)]
    private static partial Regex Heading();

    [GeneratedRegex(@"<[^>]+>")]
    private static partial Regex Tag();
}
