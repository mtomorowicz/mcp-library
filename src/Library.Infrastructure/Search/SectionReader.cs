using System.Text;
using Library.Core.Abstractions;
using Library.Core.Model;
using Library.Core.Search;

namespace Library.Infrastructure.Search;

/// <summary>Whole chapter or a chunk range as Markdown; stored chunks carry no overlap, so concatenation never repeats text.</summary>
public sealed class SectionReader(ILibraryStore store)
{
    public async Task<Section> ReadAsync(
        string slug,
        int chapter,
        int? fromChunk,
        int? toChunk,
        string? headingPath,
        int maxTokens,
        CancellationToken cancellationToken)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(maxTokens, 1);
        var book = await BookLookup.RequireAsync(store, slug, cancellationToken).ConfigureAwait(false);
        var toc = await store.GetTocAsync(book.Slug, cancellationToken).ConfigureAwait(false);
        var entry = toc.FirstOrDefault(t => t.Ordinal == chapter)
            ?? throw new UnknownChapterException(book.Slug, chapter, toc.Select(t => t.Ordinal).ToList());

        var chunks = await store.ReadChunksAsync(book.Slug, chapter, fromChunk, toChunk, cancellationToken).ConfigureAwait(false);
        if (!string.IsNullOrWhiteSpace(headingPath))
        {
            chunks = UnderHeading(chunks, headingPath);
        }

        var markdown = new StringBuilder();
        var tokens = 0;
        int? truncatedAt = null;
        int? first = null;
        int? last = null;
        foreach (var chunk in chunks)
        {
            // Always return at least one chunk, so a chunk larger than the cap is still readable.
            if (first is not null && tokens + chunk.Tokens > maxTokens)
            {
                truncatedAt = chunk.Ordinal;
                break;
            }

            markdown.Append("<!-- chunk ").Append(chunk.Ordinal).Append(" · ").Append(chunk.HeadingPath).Append(" -->\n")
                .Append(chunk.Content.Trim()).Append("\n\n");
            tokens += chunk.Tokens;
            first ??= chunk.Ordinal;
            last = chunk.Ordinal;
        }

        return new Section(book.Slug, book.Title, chapter, entry.Title, first, last, tokens, truncatedAt, markdown.ToString().TrimEnd());
    }

    /// <summary>The contiguous run of chunks whose heading path contains the requested text, case-insensitively.</summary>
    private static List<ChunkRecord> UnderHeading(IReadOnlyList<ChunkRecord> chunks, string headingPath)
    {
        var needle = Squash(headingPath);
        var matches = chunks.Where(c => Squash(c.HeadingPath).Contains(needle, StringComparison.OrdinalIgnoreCase)).Select(c => c.Ordinal).ToList();
        if (matches.Count == 0)
        {
            return [];
        }

        var (from, to) = (matches.Min(), matches.Max());
        return chunks.Where(c => c.Ordinal >= from && c.Ordinal <= to).ToList();
    }

    private static string Squash(string text) => string.Join(' ', text.Split((char[])[' ', '\t', '\n'], StringSplitOptions.RemoveEmptyEntries));
}
