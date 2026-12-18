using System.IO.Compression;
using System.Xml;
using System.Xml.Linq;

namespace Library.Infrastructure.Conversion.Epub;

/// <summary>The picture an EPUB names as its cover, read straight from the file.</summary>
public sealed record EpubCover(byte[] Content, string ContentType)
{
    /// <summary>Far above any real cover; a book may claim anything.</summary>
    private const int MaxBytes = 20 * 1024 * 1024;

    private static readonly XNamespace Opf = "http://www.idpf.org/2007/opf";

    /// <returns>Null when the file is no EPUB or names no cover that is a JPEG, PNG, GIF or WebP.</returns>
    public static EpubCover? Read(string path)
    {
        try
        {
            using var zip = ZipFile.OpenRead(path);
            var opfPath = EpubPackage.ReadOpfPath(zip);
            var opf = EpubPackage.LoadXml(zip, opfPath);
            foreach (var href in Candidates(opf))
            {
                if (zip.GetEntry(EpubPackage.Resolve(EpubPackage.DirectoryOf(opfPath), href)) is { Length: > 0 and <= MaxBytes } entry
                    && Load(entry) is { } content && ContentTypeOf(content) is { } type)
                {
                    return new EpubCover(content, type);
                }
            }

            return null;
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or XmlException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>EPUB 3 marks the item, EPUB 2 names its id in a meta element, and some producers put the address there.</summary>
    private static IEnumerable<string> Candidates(XDocument opf)
    {
        var items = opf.Descendants(Opf + "item").Where(i => i.Attribute("href") is not null).ToList();
        foreach (var item in items.Where(i => (i.Attribute("properties")?.Value ?? "").Split(' ').Contains("cover-image")))
        {
            yield return item.Attribute("href")!.Value;
        }

        foreach (var name in opf.Descendants(Opf + "meta").Where(m => m.Attribute("name")?.Value == "cover").Select(m => m.Attribute("content")?.Value).OfType<string>())
        {
            yield return items.Find(i => i.Attribute("id")?.Value == name)?.Attribute("href")?.Value ?? name;
        }
    }

    /// <summary>The size in the directory of a zip is a claim, so the reading itself stops at it.</summary>
    private static byte[]? Load(ZipArchiveEntry entry)
    {
        var content = new byte[entry.Length];
        using var stream = entry.Open();
        return stream.ReadAtLeast(content, content.Length, throwOnEndOfStream: false) == content.Length ? content : null;
    }

    private static string? ContentTypeOf(ReadOnlySpan<byte> content) =>
        content.StartsWith((ReadOnlySpan<byte>)[0xFF, 0xD8, 0xFF]) ? "image/jpeg"
        : content.StartsWith((ReadOnlySpan<byte>)[0x89, 0x50, 0x4E, 0x47]) ? "image/png"
        : content.StartsWith("GIF8"u8) ? "image/gif"
        : content.Length > 12 && content.StartsWith("RIFF"u8) && content[8..].StartsWith("WEBP"u8) ? "image/webp"
        : null;
}
