using System.Globalization;
using System.IO.Compression;
using System.Xml.Linq;

namespace Library.Infrastructure.Conversion.Epub;

/// <summary>Reads the OPF package document, the reading order and the navigation document of an EPUB 2 or 3 file.</summary>
public sealed class EpubPackage
{
    private static readonly XNamespace Container = "urn:oasis:names:tc:opendocument:xmlns:container";
    private static readonly XNamespace Opf = "http://www.idpf.org/2007/opf";
    private static readonly XNamespace Dc = "http://purl.org/dc/elements/1.1/";
    private static readonly XNamespace Ncx = "http://www.daisy.org/z3986/2005/ncx/";
    private static readonly XNamespace Xhtml = "http://www.w3.org/1999/xhtml";
    private static readonly XNamespace EpubNs = "http://www.idpf.org/2007/ops";

    private EpubPackage(string path, EpubMetadata metadata, IReadOnlyList<string> spine, IReadOnlyList<NavEntry> navigation)
    {
        Path = path;
        Metadata = metadata;
        Spine = spine;
        Navigation = navigation;
    }

    public string Path { get; }

    public EpubMetadata Metadata { get; }

    /// <summary>Content documents in reading order, as zip entry names.</summary>
    public IReadOnlyList<string> Spine { get; }

    /// <summary>Top-level table-of-contents entries in document order, as zip entry names plus optional fragment.</summary>
    public IReadOnlyList<NavEntry> Navigation { get; }

    public static EpubPackage Open(string path)
    {
        using var zip = ZipFile.OpenRead(path);
        var opfPath = ReadOpfPath(zip);
        var opfDirectory = DirectoryOf(opfPath);
        var opf = LoadXml(zip, opfPath);

        var metadata = ReadMetadata(opf);
        var manifest = opf.Descendants(Opf + "item")
            .Where(i => i.Attribute("id") is not null && i.Attribute("href") is not null)
            .ToDictionary(
                i => i.Attribute("id")!.Value,
                i => (Href: Resolve(opfDirectory, i.Attribute("href")!.Value), MediaType: i.Attribute("media-type")?.Value ?? "", Properties: i.Attribute("properties")?.Value ?? ""));

        var spine = opf.Descendants(Opf + "itemref")
            .Select(r => r.Attribute("idref")?.Value)
            .Where(id => id is not null && manifest.ContainsKey(id))
            .Select(id => manifest[id!].Href)
            .ToList();

        var navigation = ReadNavigation(zip, opf, manifest, opfDirectory);
        return new EpubPackage(path, metadata, spine, navigation);
    }

    public void ExtractTo(string directory)
    {
        ZipFile.ExtractToDirectory(Path, directory, overwriteFiles: true);
    }

    internal static string ReadOpfPath(ZipArchive zip)
    {
        var container = LoadXml(zip, "META-INF/container.xml");
        return container.Descendants(Container + "rootfile").FirstOrDefault()?.Attribute("full-path")?.Value
            ?? throw new InvalidDataException("EPUB container.xml names no rootfile");
    }

    private static EpubMetadata ReadMetadata(XDocument opf)
    {
        var meta = opf.Root?.Element(Opf + "metadata") ?? throw new InvalidDataException("OPF has no metadata element");
        string? First(XName name) => meta.Elements(name).Select(e => e.Value.Trim()).FirstOrDefault(v => v.Length > 0);

        var creators = meta.Elements(Dc + "creator").Select(e => StripMarkup(e.Value)).OfType<string>().ToList();
        var identifiers = meta.Elements(Dc + "identifier").Select(e => e.Value.Trim()).ToList();
        var isbn = identifiers
            .Select(ExtractIsbn)
            .FirstOrDefault(i => i is not null);

        return new EpubMetadata(
            Title: First(Dc + "title") ?? "",
            Creators: creators,
            Year: ParseYear(First(Dc + "date")),
            Language: NormaliseLanguage(First(Dc + "language")),
            Isbn: isbn,
            Publisher: First(Dc + "publisher"),
            Description: StripMarkup(First(Dc + "description")));
    }

    private static List<NavEntry> ReadNavigation(
        ZipArchive zip,
        XDocument opf,
        Dictionary<string, (string Href, string MediaType, string Properties)> manifest,
        string opfDirectory)
    {
        // EPUB 3 navigation document first, then the EPUB 2 NCX.
        var navItem = manifest.Values.FirstOrDefault(m => m.Properties.Split(' ').Contains("nav"));
        if (navItem.Href is not null && zip.GetEntry(navItem.Href) is not null)
        {
            var entries = ReadNavXhtml(LoadXml(zip, navItem.Href), DirectoryOf(navItem.Href));
            if (entries.Count > 0)
            {
                return entries;
            }
        }

        var tocId = opf.Descendants(Opf + "spine").FirstOrDefault()?.Attribute("toc")?.Value;
        var ncxHref = tocId is not null && manifest.TryGetValue(tocId, out var ncxItem)
            ? ncxItem.Href
            : manifest.Values.FirstOrDefault(m => m.MediaType == "application/x-dtbncx+xml").Href;
        if (ncxHref is not null && zip.GetEntry(ncxHref) is not null)
        {
            return ReadNcx(LoadXml(zip, ncxHref), DirectoryOf(ncxHref));
        }

        _ = opfDirectory;
        return [];
    }

    private static List<NavEntry> ReadNavXhtml(XDocument nav, string navDirectory)
    {
        var toc = nav.Descendants(Xhtml + "nav").FirstOrDefault(n => (string?)n.Attribute(EpubNs + "type") == "toc")
            ?? nav.Descendants(Xhtml + "nav").FirstOrDefault();
        var list = toc?.Element(Xhtml + "ol");
        if (list is null)
        {
            return [];
        }

        return Flatten(ReadNavList(list, navDirectory));
    }

    private static List<NavNode> ReadNavList(XElement list, string navDirectory)
    {
        var nodes = new List<NavNode>();
        foreach (var li in list.Elements(Xhtml + "li"))
        {
            var a = li.Element(Xhtml + "a");
            var nested = li.Element(Xhtml + "ol");
            var children = nested is null ? [] : ReadNavList(nested, navDirectory);
            if (a?.Attribute("href") is null)
            {
                // A <span> heading with no link only groups its children.
                nodes.AddRange(children);
                continue;
            }

            var title = string.Concat(a.DescendantNodes().OfType<XText>().Select(t => t.Value)).Trim();
            nodes.Add(new NavNode(NavEntry.From(title, a.Attribute("href")!.Value, navDirectory), children));
        }

        return nodes;
    }

    /// <summary>
    /// Top-level entries, except that a part divider contributes its own entry and then its children: a book whose
    /// table of contents nests chapters under parts would otherwise collapse into one chapter per part. The same
    /// goes for a "Contents" entry: a table of contents built from heading levels (Project Gutenberg) hangs the
    /// whole book under the contents heading. The contents page's own lines come along with it ("PART I" in the
    /// list, then the real "PART I"); of two entries with one title the later is the chapter.
    /// </summary>
    internal static List<NavEntry> Flatten(IReadOnlyList<NavNode> nodes)
    {
        var entries = new List<(NavEntry Entry, bool UnderContents)>();
        Collect(nodes, underContents: false, entries);
        return entries
            .Where((e, i) => !e.UnderContents || !entries.Skip(i + 1).Any(later => later.Entry.Title == e.Entry.Title))
            .Select(e => e.Entry)
            .ToList();
    }

    private static void Collect(IReadOnlyList<NavNode> nodes, bool underContents, List<(NavEntry Entry, bool UnderContents)> entries)
    {
        foreach (var node in nodes)
        {
            entries.Add((node.Entry, underContents));
            if (node.Children.Count > 0 && ChapterPlanner.IsDivider(node.Entry.Title))
            {
                Collect(node.Children, underContents, entries);
            }
            else if (node.Children.Count > 0 && ChapterPlanner.IsContents(node.Entry.Title))
            {
                Collect(node.Children, underContents: true, entries);
            }
        }
    }

    private static List<NavEntry> ReadNcx(XDocument ncx, string ncxDirectory)
    {
        var navMap = ncx.Descendants(Ncx + "navMap").FirstOrDefault();
        if (navMap is null)
        {
            return [];
        }

        return Flatten(ReadNavPoints(navMap, ncxDirectory));
    }

    private static List<NavNode> ReadNavPoints(XElement parent, string ncxDirectory)
    {
        var nodes = new List<NavNode>();
        foreach (var point in parent.Elements(Ncx + "navPoint"))
        {
            var src = point.Element(Ncx + "content")?.Attribute("src")?.Value;
            var children = ReadNavPoints(point, ncxDirectory);
            if (src is null)
            {
                nodes.AddRange(children);
                continue;
            }

            var label = point.Element(Ncx + "navLabel")?.Element(Ncx + "text")?.Value.Trim() ?? "";
            nodes.Add(new NavNode(NavEntry.From(label, src, ncxDirectory), children));
        }

        return nodes;
    }

    internal static XDocument LoadXml(ZipArchive zip, string entryName)
    {
        var entry = zip.GetEntry(entryName) ?? throw new InvalidDataException($"EPUB entry {entryName} is missing");
        using var stream = entry.Open();
        return XDocument.Load(stream, LoadOptions.None);
    }

    internal static string DirectoryOf(string entryName)
    {
        var slash = entryName.LastIndexOf('/');
        return slash < 0 ? "" : entryName[..(slash + 1)];
    }

    internal static string Resolve(string directory, string href)
    {
        var decoded = Uri.UnescapeDataString(href);
        var segments = new List<string>(directory.Split('/', StringSplitOptions.RemoveEmptyEntries));
        foreach (var segment in decoded.Split('/'))
        {
            if (segment == "..")
            {
                if (segments.Count > 0)
                {
                    segments.RemoveAt(segments.Count - 1);
                }
            }
            else if (segment != "." && segment.Length > 0)
            {
                segments.Add(segment);
            }
        }

        return string.Join('/', segments);
    }

    /// <summary>Publisher blurbs often arrive as escaped HTML; the catalogue wants plain text.</summary>
    internal static string? StripMarkup(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        var plain = System.Net.WebUtility.HtmlDecode(System.Text.RegularExpressions.Regex.Replace(text, "<[^>]+>", " "));
        plain = string.Join(' ', plain.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        return plain.Length == 0 ? null : plain;
    }

    private static string? ExtractIsbn(string identifier)
    {
        var digits = new string(identifier.Where(c => char.IsAsciiDigit(c) || c is 'X' or 'x').ToArray());
        if (identifier.Contains("isbn", StringComparison.OrdinalIgnoreCase) && digits.Length is 10 or 13)
        {
            return digits.ToUpperInvariant();
        }

        return digits.Length == 13 && (digits.StartsWith("978", StringComparison.Ordinal) || digits.StartsWith("979", StringComparison.Ordinal)) ? digits : null;
    }

    private static int? ParseYear(string? date)
    {
        if (date is null || date.Length < 4 || !int.TryParse(date.AsSpan(0, 4), NumberStyles.None, CultureInfo.InvariantCulture, out var year))
        {
            return null;
        }

        return year is >= 1400 and <= 2200 ? year : null;
    }

    /// <summary>"en-US" → "en"; placeholders some producers write ("none", "und", "unknown") count as not declared.</summary>
    internal static string NormaliseLanguage(string? language)
    {
        if (string.IsNullOrWhiteSpace(language))
        {
            return "";
        }

        var dash = language.IndexOfAny(['-', '_']);
        var primary = (dash > 0 ? language[..dash] : language).Trim().ToLowerInvariant();
        var valid = primary.Length is 2 or 3 && primary.All(char.IsAsciiLetterLower) && primary is not ("und" or "zxx" or "mul" or "mis");
        return valid ? primary : "";
    }
}

/// <summary>Metadata as declared by the publisher; empty fields stay empty for manual completion, never guessed.</summary>
public sealed record EpubMetadata(string Title, IReadOnlyList<string> Creators, int? Year, string Language, string? Isbn, string? Publisher, string? Description = null);

/// <summary>A table-of-contents entry with its nested entries, before flattening.</summary>
public sealed record NavNode(NavEntry Entry, IReadOnlyList<NavNode> Children);

/// <param name="Href">Zip entry name of the content document.</param>
/// <param name="Fragment">Element id inside the document when the entry points into the middle of a file.</param>
public sealed record NavEntry(string Title, string Href, string? Fragment)
{
    public static NavEntry From(string title, string rawHref, string baseDirectory)
    {
        var hash = rawHref.IndexOf('#', StringComparison.Ordinal);
        var path = hash < 0 ? rawHref : rawHref[..hash];
        var fragment = hash < 0 || hash == rawHref.Length - 1 ? null : rawHref[(hash + 1)..];
        var oneLine = string.Join(' ', title.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        return new NavEntry(oneLine, EpubPackage.Resolve(baseDirectory, path), fragment);
    }
}
