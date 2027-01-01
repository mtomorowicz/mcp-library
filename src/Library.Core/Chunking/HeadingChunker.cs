using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Library.Core.Abstractions;
using Library.Core.Model;

namespace Library.Core.Chunking;

/// <summary>
/// Chunker version 4. Every section down to level three is a unit; units below the minimum merge into the next
/// sibling (or the previous one when last) as long as the result stays within the maximum; units above the maximum
/// split on block boundaries into balanced pieces, never inside a fence, a table or a displayed formula unless that
/// block alone exceeds the maximum. Such a block is cut by lines, at a blank line or in front of a line that starts
/// in the first column where there is one, and each piece is fenced again. Stored content carries no overlap; the
/// embedded text of a continuation piece is prefixed with the tail of the piece before it, so the vector keeps
/// context while read-back stays clean.
/// Version history: 1 kept oversize fences and tables whole; 2 closed a code block on any fence line, so a block
/// holding a shorter fence leaked headings, and cut the "#" off a heading ending in "C#"; 3 merged a small section
/// into a neighbour even when the two together exceeded the maximum, and cut a long listing wherever the budget
/// ran out, between a definition's name and its body as readily as between two definitions.
/// </summary>
public sealed class HeadingChunker(ChunkingOptions options, ITokenCounter tokens) : IChunker
{
    public const string PathSeparator = " › ";

    public int Version => 4;

    public IReadOnlyList<Chunk> Chunk(string bookSlug, int chapterOrdinal, ChapterDocument chapter)
    {
        var units = new List<Unit>();
        var rootPath = new[] { chapter.BookTitle, chapter.ChapterTitle };
        foreach (var section in chapter.Sections)
        {
            Collect(section, rootPath, isRoot: true, chapter.ChapterTitle, units);
        }

        if (units.Count == 0)
        {
            return [];
        }

        // Split before merging: a tiny trailing section then joins the last piece of its big neighbour instead of
        // pulling the whole neighbour under a shorter heading path.
        var pieces = SplitLarge(units);
        MergeSmall(pieces);
        return Finish(bookSlug, chapterOrdinal, pieces);
    }

    private void Collect(Section section, string[] parentPath, bool isRoot, string chapterTitle, List<Unit> units)
    {
        // The chapter heading repeats the chapter title; it adds nothing to the path.
        var isTitle = isRoot && string.Equals(Squash(section.Heading), Squash(chapterTitle), StringComparison.Ordinal);
        var path = isTitle ? parentPath : [.. parentPath, section.Heading];
        var headingLine = isTitle ? "" : new string('#', section.Level) + " " + section.Heading;
        var body = section.Body.Trim();
        var hasBody = body.Length > 0;
        if (hasBody || section.Children.Count == 0)
        {
            var content = headingLine.Length == 0 ? body : hasBody ? headingLine + "\n\n" + body : headingLine;
            units.Add(new Unit(path, content, tokens.Count(content)));
        }

        foreach (var child in section.Children)
        {
            Collect(child, path, isRoot: false, chapterTitle, units);
        }
    }

    private void MergeSmall(List<Piece> pieces)
    {
        // A small piece between two that are both too full to take it stays as it is.
        var settled = new HashSet<Piece>(ReferenceEqualityComparer.Instance);
        while (pieces.Count > 1)
        {
            var i = pieces.FindIndex(p => p.Tokens < options.MinTokens && !settled.Contains(p));
            if (i < 0)
            {
                return;
            }

            var piece = pieces[i];
            var next = i + 1 < pieces.Count ? Join(piece, pieces[i + 1]) : null;
            var previous = i > 0 ? Join(pieces[i - 1], piece) : null;
            var forwardFits = next is not null && next.Tokens <= options.MaxTokens;
            var backwardFits = previous is not null && previous.Tokens <= options.MaxTokens;
            if (forwardFits && (i == 0 || SameParent(piece, pieces[i + 1]) || IsChildOf(pieces[i + 1], piece) || !backwardFits))
            {
                pieces[i] = next!;
                pieces.RemoveAt(i + 1);
            }
            else if (backwardFits)
            {
                pieces[i - 1] = previous!;
                pieces.RemoveAt(i);
            }
            else
            {
                settled.Add(piece);
            }
        }
    }

    private Piece Join(Piece first, Piece second)
    {
        var content = first.Content + "\n\n" + second.Content;
        var path = SamePath(first, second) ? first.Path : CommonPrefix(first.Path, second.Path);
        // The joined text starts where the first piece started, so only the first piece's overlap applies.
        return new Piece(path, content, tokens.Count(content), first.Overlap);
    }

    private List<Piece> SplitLarge(List<Unit> units)
    {
        var pieces = new List<Piece>();
        foreach (var unit in units)
        {
            if (unit.Tokens <= options.MaxTokens)
            {
                pieces.Add(new Piece(unit.Path, unit.Content, unit.Tokens, Overlap: null));
                continue;
            }

            var blocks = MarkdownSections.Blocks(unit.Content).Select(b => (Text: b, Tokens: tokens.Count(b))).SelectMany(Bounded).ToList();
            var count = (int)Math.Ceiling(unit.Tokens / (double)options.TargetTokens);
            var ideal = (int)Math.Ceiling(unit.Tokens / (double)count);
            var current = new List<(string Text, int Tokens)>();
            var currentTokens = 0;
            List<(string Text, int Tokens)>? previous = null;
            foreach (var block in blocks)
            {
                if (current.Count > 0 && (currentTokens + block.Tokens > options.MaxTokens || currentTokens >= ideal))
                {
                    pieces.Add(MakePiece(unit.Path, current, currentTokens, previous));
                    previous = current;
                    current = [];
                    currentTokens = 0;
                }

                current.Add(block);
                currentTokens += block.Tokens;
            }

            if (current.Count > 0)
            {
                pieces.Add(MakePiece(unit.Path, current, currentTokens, previous));
            }
        }

        return pieces;
    }

    /// <summary>
    /// A block above the maximum (a long listing, table or displayed formula, which Blocks() keeps whole) could not be
    /// embedded at all, so it is cut by lines; every cut of a fence is closed and reopened with the same info string,
    /// every cut of a formula gets its <c>$$</c> again, and every cut of a table repeats the header rows, so each piece
    /// is still valid Markdown. A single line above the budget stays whole.
    /// </summary>
    private IEnumerable<(string Text, int Tokens)> Bounded((string Text, int Tokens) block)
    {
        if (block.Tokens <= options.MaxTokens)
        {
            yield return block;
            yield break;
        }

        var lines = block.Text.Split('\n');
        string[] head = [];
        string[] tail = [];
        var code = false;
        if (lines.Length > 2 && MarkdownSections.IsFence(lines[0]) && MarkdownSections.IsFence(lines[^1]))
        {
            (head, tail, lines, code) = ([lines[0]], [lines[^1]], lines[1..^1], true);
        }
        else if (lines.Length > 2 && MarkdownSections.IsFormulaDelimiter(lines[0]) && MarkdownSections.IsFormulaDelimiter(lines[^1]))
        {
            (head, tail, lines) = ([lines[0]], [lines[^1]], lines[1..^1]);
        }
        else if (lines.Length > 2 && lines[0].StartsWith('|') && lines[1].StartsWith('|') && lines[1].Contains("---", StringComparison.Ordinal))
        {
            (head, lines) = (lines[..2], lines[2..]);
        }

        var overhead = tokens.Count(string.Join('\n', [.. head, .. tail]));
        var budget = Math.Max(options.MaxTokens - overhead, options.MinTokens);
        var current = new List<(string Text, int Tokens)>();
        var used = 0;
        foreach (var line in lines)
        {
            var count = tokens.Count(line);
            while (current.Count > 0 && used + count > budget)
            {
                var cut = CutPoint(current, used, line, code);
                yield return Wrap(current[..cut]);
                current = current[cut..].SkipWhile(l => string.IsNullOrWhiteSpace(l.Text)).ToList();
                used = current.Sum(l => l.Tokens);
            }

            current.Add((line, count));
            used += count;
        }

        if (current.Any(l => !string.IsNullOrWhiteSpace(l.Text)))
        {
            yield return Wrap(current);
        }

        (string Text, int Tokens) Wrap(List<(string Text, int Tokens)> body)
        {
            var kept = body.Select(l => l.Text).ToList();
            while (kept.Count > 1 && string.IsNullOrWhiteSpace(kept[^1]))
            {
                kept.RemoveAt(kept.Count - 1);
            }

            var text = string.Join('\n', [.. head, .. kept, .. tail]);
            return (text, tokens.Count(text));
        }
    }

    /// <summary>
    /// How many of the lines go into the piece that is full. All of them, unless its second half holds a better
    /// place, in this order: a blank line with a line that starts in the first column after it, where one
    /// definition has ended and the next begins; in code, such a line without the blank one; any blank line. A
    /// specification cut between a name and its body reads as two broken definitions; cut between two definitions
    /// it reads as what it is.
    /// </summary>
    private static int CutPoint(List<(string Text, int Tokens)> lines, int used, string next, bool code)
    {
        var between = 0;
        var opening = 0;
        var blank = 0;
        var before = used;
        for (var i = lines.Count; i > 0; i--)
        {
            var line = i < lines.Count ? lines[i].Text : next;
            var previous = lines[i - 1].Text;
            if (string.IsNullOrWhiteSpace(line))
            {
                blank = blank == 0 ? i : blank;
            }
            else if (Opens(line))
            {
                if (string.IsNullOrWhiteSpace(previous))
                {
                    between = i;
                    break;
                }

                opening = opening == 0 && code ? i : opening;
            }

            before -= lines[i - 1].Tokens;
            if (before < used / 2)
            {
                break;
            }
        }

        return between > 0 ? between : opening > 0 ? opening : blank > 0 ? blank : lines.Count;
    }

    /// <summary>A line in the first column that says something: not the brace that opens or closes a body.</summary>
    private static bool Opens(string line) => !char.IsWhiteSpace(line[0]) && line.Any(char.IsLetterOrDigit);

    private Piece MakePiece(string[] path, List<(string Text, int Tokens)> blocks, int pieceTokens, List<(string Text, int Tokens)>? previous)
    {
        var content = string.Join("\n\n", blocks.Select(b => b.Text));
        if (previous is null)
        {
            return new Piece(path, content, pieceTokens, Overlap: null);
        }

        // Trailing blocks of the previous piece, up to the overlap budget. Prose paragraphs often exceed the budget on
        // their own, so the last one is taken anyway unless it is far over or is code or a table.
        var budget = options.TargetTokens * options.OverlapPercent / 100;
        var taken = new List<string>();
        var used = 0;
        for (var i = previous.Count - 1; i >= 0; i--)
        {
            if (used + previous[i].Tokens > budget)
            {
                break;
            }

            taken.Insert(0, previous[i].Text);
            used += previous[i].Tokens;
        }

        var last = previous[^1];
        if (taken.Count == 0 && last.Tokens <= 3 * budget && !MarkdownSections.IsFence(last.Text) && !last.Text.StartsWith('|'))
        {
            taken.Add(last.Text);
        }

        return new Piece(path, content, pieceTokens, taken.Count == 0 ? null : string.Join("\n\n", taken));
    }

    private List<Chunk> Finish(string bookSlug, int chapterOrdinal, List<Piece> pieces)
    {
        var chunks = new List<Chunk>(pieces.Count);
        for (var ordinal = 0; ordinal < pieces.Count; ordinal++)
        {
            var piece = pieces[ordinal];
            var headingPath = string.Join(PathSeparator, piece.Path);
            var embedText = piece.Overlap is null
                ? headingPath + "\n\n" + piece.Content
                : headingPath + "\n\n" + piece.Overlap + "\n\n" + piece.Content;
            chunks.Add(new Chunk(
                ChunkId(bookSlug, chapterOrdinal, ordinal, Version),
                ordinal,
                headingPath,
                piece.Content,
                embedText,
                piece.Tokens,
                Sha256(embedText)));
        }

        return chunks;
    }

    /// <summary>Stable address of a chunk: the same book, chapter, position and chunker version always give the same id.</summary>
    public static string ChunkId(string bookSlug, int chapterOrdinal, int ordinal, int version) =>
        Sha256(string.Create(CultureInfo.InvariantCulture, $"{bookSlug}|{chapterOrdinal}|{ordinal}|{version}"));

    public static string Sha256(string text) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)));

    private static string Squash(string text) => string.Join(' ', text.Split(' ', StringSplitOptions.RemoveEmptyEntries));

    private static bool SamePath(Piece a, Piece b) => a.Path.AsSpan().SequenceEqual(b.Path);

    private static bool SameParent(Piece a, Piece b) =>
        a.Path.Length == b.Path.Length && a.Path.AsSpan(0, a.Path.Length - 1).SequenceEqual(b.Path.AsSpan(0, b.Path.Length - 1));

    private static bool IsChildOf(Piece child, Piece parent) =>
        child.Path.Length == parent.Path.Length + 1 && child.Path.AsSpan(0, parent.Path.Length).SequenceEqual(parent.Path);

    private static string[] CommonPrefix(string[] a, string[] b)
    {
        var n = 0;
        while (n < a.Length && n < b.Length && string.Equals(a[n], b[n], StringComparison.Ordinal))
        {
            n++;
        }

        // Never shorter than book and chapter.
        return a[..Math.Max(n, Math.Min(2, a.Length))];
    }

    private sealed record Unit(string[] Path, string Content, int Tokens);

    private sealed record Piece(string[] Path, string Content, int Tokens, string? Overlap);
}
