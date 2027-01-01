using System.Globalization;
using System.Text.RegularExpressions;

namespace Library.Infrastructure.Conversion.Epub;

/// <param name="Spine">Reading order with every cut document replaced by its pieces.</param>
/// <param name="Navigation">The same entries, each pointing at the piece that holds its anchor.</param>
/// <param name="Documents">Content of every document that changed or was created, by name.</param>
public sealed record SplitSpine(IReadOnlyList<string> Spine, IReadOnlyList<NavEntry> Navigation, IReadOnlyDictionary<string, string> Documents);

/// <summary>
/// Cuts a content document where the table of contents says a later chapter begins inside it. Project Gutenberg
/// and many converted EPUBs put several chapters, or a chapter and the licence, into one file; without the cut the
/// whole file goes under the title of its first entry. The first entry of a document always names its top, so a
/// book with one entry per file is left exactly as it is.
/// </summary>
public static partial class AnchorSplitter
{
    public static SplitSpine Apply(IReadOnlyList<string> spine, IReadOnlyList<NavEntry> navigation, Func<string, string?> read)
    {
        var known = spine.ToHashSet(StringComparer.Ordinal);
        var newSpine = new List<string>(spine.Count);
        var moved = new Dictionary<(string Href, string Fragment), string>();
        var documents = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var document in spine)
        {
            newSpine.Add(document);
            var entries = navigation.Where(e => e.Href == document).ToList();
            var later = entries.Skip(1)
                .Where(e => e.Fragment is not null && e.Fragment != entries[0].Fragment && !Subsection().IsMatch(e.Title))
                .Select(e => e.Fragment!)
                .Distinct(StringComparer.Ordinal)
                .ToList();
            if (later.Count == 0 || read(document) is not { } html)
            {
                continue;
            }

            var pieces = Split(html, later);
            if (pieces.Count < 2)
            {
                continue;
            }

            documents[document] = pieces[0].Html;
            for (var i = 1; i < pieces.Count; i++)
            {
                var name = PieceName(document, i, known);
                known.Add(name);
                newSpine.Add(name);
                documents[name] = pieces[i].Html;
                foreach (var fragment in pieces[i].Fragments)
                {
                    moved[(document, fragment)] = name;
                }
            }
        }

        var newNavigation = navigation
            .Select(e => e.Fragment is not null && moved.TryGetValue((e.Href, e.Fragment), out var name) ? e with { Href = name } : e)
            .ToList();
        return new SplitSpine(newSpine, newNavigation, documents);
    }

    /// <summary>
    /// Pieces of one document in order; the first starts at the top. Each later piece starts at one of the anchors
    /// and lists every anchor it holds. An anchor that is missing, or has no text between it and the cut before it,
    /// starts nothing.
    /// </summary>
    public static IReadOnlyList<AnchorPiece> Split(string html, IReadOnlyList<string> fragments)
    {
        var open = BodyOpen().Match(html);
        var bodyStart = open.Success ? open.Index + open.Length : 0;
        var close = html.LastIndexOf("</body", StringComparison.OrdinalIgnoreCase);
        var bodyEnd = close > bodyStart ? close : html.Length;

        var anchors = new List<(int Position, string Fragment)>();
        foreach (var fragment in fragments)
        {
            var match = Regex.Match(html, string.Create(CultureInfo.InvariantCulture, $"""<[a-zA-Z][^<>]*?\s(?:xml:)?(?:id|name)\s*=\s*(["']){Regex.Escape(fragment)}\1[^<>]*>"""), RegexOptions.None, TimeSpan.FromSeconds(5));
            if (match.Success && match.Index >= bodyStart && match.Index < bodyEnd)
            {
                anchors.Add((BlockStart(html, match.Index, bodyStart), fragment));
            }
        }

        anchors.Sort((x, y) => x.Position.CompareTo(y.Position));
        var cuts = new List<(int Position, List<string> Fragments)> { (bodyStart, []) };
        foreach (var (position, fragment) in anchors)
        {
            if (HasText(html.AsSpan(cuts[^1].Position, position - cuts[^1].Position)))
            {
                cuts.Add((position, [fragment]));
            }
            else
            {
                cuts[^1].Fragments.Add(fragment);
            }
        }

        var prefix = html[..bodyStart];
        var suffix = html[bodyEnd..];
        var pieces = new List<AnchorPiece>(cuts.Count);
        for (var i = 0; i < cuts.Count; i++)
        {
            var end = i + 1 < cuts.Count ? cuts[i + 1].Position : bodyEnd;
            pieces.Add(new AnchorPiece(cuts[i].Fragments, string.Concat(prefix, html.AsSpan(cuts[i].Position, end - cuts[i].Position), suffix)));
        }

        return pieces;
    }

    /// <summary>
    /// The anchor usually sits inside the heading, and the heading inside a wrapper that opens just before it
    /// ("&lt;div class="chapter"&gt;&lt;h2&gt;&lt;a id="c3"/&gt;"); the cut goes before all of them, so the heading
    /// stays whole and in the new piece.
    /// </summary>
    private static int BlockStart(string html, int position, int floor)
    {
        while (position > floor)
        {
            var before = html.AsSpan(floor, position - floor).TrimEnd();
            if (before.IsEmpty || before[^1] != '>')
            {
                break;
            }

            var tagStart = before.LastIndexOf('<');
            if (tagStart < 0 || before.Length - tagStart < 3 || !char.IsAsciiLetter(before[tagStart + 1]) || before[^2] == '/')
            {
                break;
            }

            position = floor + tagStart;
        }

        return position;
    }

    private static bool HasText(ReadOnlySpan<char> html)
    {
        var inTag = false;
        foreach (var c in html)
        {
            if (c == '<')
            {
                inTag = true;
            }
            else if (c == '>')
            {
                inTag = false;
            }
            else if (!inTag && !char.IsWhiteSpace(c))
            {
                return true;
            }
        }

        return false;
    }

    private static string PieceName(string document, int index, HashSet<string> taken)
    {
        var dot = document.LastIndexOf('.');
        var slash = document.LastIndexOf('/');
        var (stem, extension) = dot > slash ? (document[..dot], document[dot..]) : (document, "");
        var name = string.Create(CultureInfo.InvariantCulture, $"{stem}.part{index}{extension}");
        while (taken.Contains(name))
        {
            stem += "_";
            name = string.Create(CultureInfo.InvariantCulture, $"{stem}.part{index}{extension}");
        }

        return name;
    }

    [GeneratedRegex(@"<body\b[^>]*>", RegexOptions.IgnoreCase, BookText.MatchTimeout)]
    private static partial Regex BodyOpen();

    // "1.1 Lists" in a flat table of contents is a section of the chapter it sits in, not a chapter.
    [GeneratedRegex(@"^\s*\d{1,3}\.\d", RegexOptions.None, BookText.MatchTimeout)]
    private static partial Regex Subsection();
}

/// <param name="Fragments">Anchors of the table of contents that fall inside this piece; none for the top of a document.</param>
public sealed record AnchorPiece(IReadOnlyList<string> Fragments, string Html);
