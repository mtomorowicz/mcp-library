using System.Text;
using System.Text.RegularExpressions;

namespace Library.Infrastructure.Conversion.Pdf;

/// <summary>Title and author from the PDF information dictionary, read with a byte scan: enough for a label, no PDF library needed.</summary>
public static partial class PdfInfo
{
    private const int ScanLimit = 4 * 1024 * 1024;

    public static (string? Title, string? Author) Read(string path)
    {
        using var stream = File.OpenRead(path);
        var length = (int)Math.Min(stream.Length, ScanLimit);
        var head = new byte[length];
        stream.ReadExactly(head, 0, length);
        var text = Encoding.Latin1.GetString(head);

        string? tail = null;
        if (stream.Length > ScanLimit)
        {
            // The information dictionary is usually written last.
            stream.Seek(-ScanLimit, SeekOrigin.End);
            var buffer = new byte[ScanLimit];
            stream.ReadExactly(buffer, 0, ScanLimit);
            tail = Encoding.Latin1.GetString(buffer);
        }

        // The end of the file first: that is where the trailer of the last save is.
        string[] parts = tail is null ? [text] : [tail, text];
        if (InformationDictionary(parts) is { } information)
        {
            return (CleanTitle(Find("Title", information)), Find("Author", information));
        }

        return (CleanTitle(Find("Title", text) ?? (tail is null ? null : Find("Title", tail))),
                Find("Author", text) ?? (tail is null ? null : Find("Author", tail)));
    }

    /// <summary>
    /// The object the trailer names as /Info, or null when it is not in what was read or is packed into a stream.
    /// Every bookmark has a /Title as well and bookmarks often come first in the file, so the first /Title found
    /// could name the book "Cover".
    /// </summary>
    private static string? InformationDictionary(string[] parts)
    {
        foreach (var withTrailer in parts)
        {
            var reference = InfoReference().Match(withTrailer);
            if (!reference.Success)
            {
                continue;
            }

            var header = new Regex($@"(?<![0-9]){reference.Groups["number"].Value}\s+{reference.Groups["generation"].Value}\s+obj\b", RegexOptions.RightToLeft);
            foreach (var part in parts)
            {
                var found = header.Match(part);
                if (found.Success)
                {
                    var end = part.IndexOf("endobj", found.Index, StringComparison.Ordinal);
                    return part[found.Index..(end < 0 ? part.Length : end)];
                }
            }

            return null;
        }

        return null;
    }

    [GeneratedRegex(@"/Info\s+(?<number>\d{1,10})\s+(?<generation>\d{1,5})\s+R\b", RegexOptions.RightToLeft, BookText.MatchTimeout)]
    private static partial Regex InfoReference();

    /// <summary>Publishers leave their build marker in the Info title ("C# in Depth / v2", "Book Title - MEAP v10"); it is not part of the title.</summary>
    internal static string? CleanTitle(string? title)
    {
        if (title is null)
        {
            return null;
        }

        var cleaned = BuildMarker().Replace(title, string.Empty).Trim();
        return cleaned.Length == 0 ? title : cleaned;
    }

    [GeneratedRegex(@"\s*(?:/|-|–|—)?\s*(?:MEAP\s*)?v\d+(?:\.\d+)?\s*$", RegexOptions.IgnoreCase, BookText.MatchTimeout)]
    private static partial Regex BuildMarker();

    private static string? Find(string key, string text)
    {
        foreach (Match match in Entry().Matches(text))
        {
            if (!string.Equals(match.Groups["key"].Value, key, StringComparison.Ordinal))
            {
                continue;
            }

            var start = match.Index + match.Length;
            var literal = text[start - 1] == '(';
            if ((literal ? Literal(text, start) : Hex(text, start)) is not { } raw)
            {
                continue;
            }

            var value = literal ? DecodeLiteral(raw) : DecodeHex(raw);
            value = value.Trim();
            if (value.Length > 0 && value.Length <= 300)
            {
                return value;
            }
        }

        return null;
    }

    // No value is followed further than this: a bracket that is never closed would otherwise be followed to the end
    // of the window, once for every such bracket, and a file made of them took minutes. A title is far shorter.
    private const int MaxRawLength = 4000;

    /// <returns>The text up to the bracket that closes the string. Brackets in pairs belong to the text: "(Programming (2nd Edition) in C)".</returns>
    private static string? Literal(string text, int start)
    {
        var depth = 0;
        var end = Math.Min(text.Length, start + MaxRawLength);
        for (var i = start; i < end; i++)
        {
            switch (text[i])
            {
                case '\\':
                    i++;
                    break;
                case '(':
                    depth++;
                    break;
                case ')' when depth == 0:
                    return text[start..i];
                case ')':
                    depth--;
                    break;
            }
        }

        return null;
    }

    private static string? Hex(string text, int start)
    {
        var end = Math.Min(text.Length, start + MaxRawLength);
        for (var i = start; i < end; i++)
        {
            if (text[i] == '>')
            {
                return text[start..i];
            }

            if (!char.IsAsciiHexDigit(text[i]) && !char.IsWhiteSpace(text[i]))
            {
                return null;
            }
        }

        return null;
    }

    private static string DecodeLiteral(string literal)
    {
        var builder = new StringBuilder(literal.Length);
        for (var i = 0; i < literal.Length; i++)
        {
            var c = literal[i];
            if (c != '\\' || i + 1 >= literal.Length)
            {
                builder.Append(c);
                continue;
            }

            var next = literal[++i];
            switch (next)
            {
                case 'n': builder.Append('\n'); break;
                case 'r': builder.Append('\r'); break;
                case 't': builder.Append('\t'); break;
                case '(' or ')' or '\\': builder.Append(next); break;
                case >= '0' and <= '7':
                    var end = i;
                    while (end < literal.Length && end < i + 3 && literal[end] is >= '0' and <= '7')
                    {
                        end++;
                    }

                    builder.Append((char)Convert.ToInt32(literal[i..end], 8));
                    i = end - 1;
                    break;
                default: builder.Append(next); break;
            }
        }

        var bytes = Encoding.Latin1.GetBytes(builder.ToString());
        return DecodeBytes(bytes);
    }

    private static string DecodeHex(string hex)
    {
        var clean = new string(hex.Where(Uri.IsHexDigit).ToArray());
        if (clean.Length % 2 == 1)
        {
            clean += "0";
        }

        return DecodeBytes(Convert.FromHexString(clean));
    }

    private static string DecodeBytes(byte[] bytes)
    {
        if (bytes.Length >= 2 && bytes[0] == 0xFE && bytes[1] == 0xFF)
        {
            return Encoding.BigEndianUnicode.GetString(bytes, 2, bytes.Length - 2);
        }

        if (bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF)
        {
            return Encoding.UTF8.GetString(bytes, 3, bytes.Length - 3);
        }

        return Encoding.Latin1.GetString(bytes);
    }

    [GeneratedRegex(@"/(?<key>Title|Author)\s{0,64}[(<]", RegexOptions.None, BookText.MatchTimeout)]
    private static partial Regex Entry();
}
