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

    private const int MaxEntries = 100_000;
    private const int MaxXmlBytes = 32 * 1024 * 1024;

    private const int MaxXmlDepth = 200;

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
        // Two items with one id: the first is the one a reading system keeps.
        var manifest = opf.Descendants(Opf + "item")
            .Where(i => i.Attribute("id") is not null && i.Attribute("href") is not null)
            .GroupBy(i => i.Attribute("id")!.Value)
            .ToDictionary(
                g => g.Key,
                g => (Href: Resolve(opfDirectory, g.First().Attribute("href")!.Value), MediaType: g.First().Attribute("media-type")?.Value ?? "", Properties: g.First().Attribute("properties")?.Value ?? ""));

        var spine = opf.Descendants(Opf + "itemref")
            .Select(r => r.Attribute("idref")?.Value)
            .Where(id => id is not null && manifest.ContainsKey(id))
            .Select(id => manifest[id!].Href)
            .ToList();

        var navigation = ReadNavigation(zip, opf, manifest, opfDirectory);
        return new EpubPackage(path, metadata, spine, navigation);
    }

    /// <summary>
    /// Unpacks the book, and stops at <paramref name="maxBytes"/>: a few kilobytes of zip can declare gigabytes, and
    /// the size an entry declares is not to be believed either, so the bytes are counted as they are written.
    /// </summary>
    public void ExtractTo(string directory, long maxBytes)
    {
        using var zip = ZipFile.OpenRead(Path);
        if (zip.Entries.Count > MaxEntries)
        {
            throw new InvalidDataException($"The EPUB holds {zip.Entries.Count} files; more than {MaxEntries} is not a book");
        }

        var root = System.IO.Path.GetFullPath(directory) + System.IO.Path.DirectorySeparatorChar;
        var buffer = new byte[81920];
        var total = 0L;
        foreach (var entry in zip.Entries)
        {
            var target = System.IO.Path.GetFullPath(System.IO.Path.Combine(root, entry.FullName));
            if (!target.StartsWith(root, StringComparison.Ordinal))
            {
                throw new InvalidDataException($"The EPUB entry {entry.FullName} leads out of the book");
            }

            if (entry.Name.Length == 0)
            {
                Directory.CreateDirectory(target);
                continue;
            }

            Directory.CreateDirectory(System.IO.Path.GetDirectoryName(target)!);
            using var input = entry.Open();
            using var output = File.Create(target);
            int read;
            while ((read = input.Read(buffer)) > 0)
            {
                total += read;
                if (total > maxBytes)
                {
                    throw new InvalidDataException($"The EPUB unpacks to more than {maxBytes / (1024 * 1024)} MB (Conversion:MaxUnpackedMb)");
                }

                output.Write(buffer, 0, read);
            }
        }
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
            var entries = TryLoadXml(zip, navItem.Href) is { } nav ? ReadNavXhtml(nav, DirectoryOf(navItem.Href)) : [];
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
            return TryLoadXml(zip, ncxHref) is { } ncx ? ReadNcx(ncx, DirectoryOf(ncxHref)) : [];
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
        using var text = new MemoryStream();
        var buffer = new byte[81920];
        int read;
        while ((read = stream.Read(buffer)) > 0)
        {
            if (text.Length + read > MaxXmlBytes)
            {
                throw new InvalidDataException($"EPUB entry {entryName} is larger than {MaxXmlBytes / (1024 * 1024)} MB");
            }

            text.Write(buffer, 0, read);
        }

        // Elements nested by the hundred thousand take minutes to load and end the process when their text is read:
        // that reading calls itself once per level, and a stack that runs out cannot be caught.
        // The reader is set up as XDocument.Load sets up its own, so both accept and refuse the same documents.
        text.Position = 0;
        using (var reader = System.Xml.XmlReader.Create(text, new System.Xml.XmlReaderSettings { DtdProcessing = System.Xml.DtdProcessing.Parse, MaxCharactersFromEntities = 10_000_000, XmlResolver = null }))
        {
            while (reader.Read())
            {
                if (reader.Depth > MaxXmlDepth)
                {
                    throw new InvalidDataException($"EPUB entry {entryName} nests its elements more than {MaxXmlDepth} deep");
                }
            }
        }

        text.Position = 0;
        return XDocument.Load(text, LoadOptions.None);
    }

    /// <returns>Null for a table of contents that is not well-formed XML ("&amp;nbsp;" without a DTD is common) or too large: the book is then read without it.</returns>
    private static XDocument? TryLoadXml(ZipArchive zip, string entryName)
    {
        try
        {
            return LoadXml(zip, entryName);
        }
        catch (Exception ex) when (ex is System.Xml.XmlException or InvalidDataException)
        {
            return null;
        }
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
        // The id it names is written in the document as it is, in the link percent-encoded: "#rozdzia%C5%82-2".
        var fragment = hash < 0 || hash == rawHref.Length - 1 ? null : Uri.UnescapeDataString(rawHref[(hash + 1)..]);
        var oneLine = string.Join(' ', title.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        return new NavEntry(oneLine, EpubPackage.Resolve(baseDirectory, path), fragment);
    }
}
