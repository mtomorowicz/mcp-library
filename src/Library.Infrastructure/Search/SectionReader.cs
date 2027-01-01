using System.Text;
using Library.Core.Abstractions;
using Library.Core.Chunking;
using Library.Core.Model;
using Library.Core.Search;
using Library.Infrastructure.Configuration;
using Library.Infrastructure.Conversion;
using Library.Infrastructure.Markdown;
using Microsoft.Extensions.Options;
using Section = Library.Core.Model.Section;

namespace Library.Infrastructure.Search;

/// <summary>Whole chapter or a chunk range as Markdown; stored chunks carry no overlap, so concatenation never repeats text.</summary>
public sealed class SectionReader(ILibraryStore store, IChunker chunker, IOptions<LibraryOptions> library)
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

        // A chapter kept out of search has no stored chunks; its file is cut the same way, so a range means the same.
        var chunks = entry.Skip
            ? await FromFileAsync(book, entry, fromChunk, toChunk, cancellationToken).ConfigureAwait(false)
            : await store.ReadChunksAsync(book.Slug, chapter, fromChunk, toChunk, cancellationToken).ConfigureAwait(false);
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

        return new Section(book.Slug, book.Title, chapter, entry.Title, first, last, tokens, truncatedAt, markdown.ToString().TrimEnd(), entry.Skip);
    }

    private async Task<IReadOnlyList<ChunkRecord>> FromFileAsync(Book book, TocEntry entry, int? fromChunk, int? toChunk, CancellationToken cancellationToken)
    {
        var directory = Path.GetFullPath(Path.Combine(library.Value.DataRoot, "md", book.Slug));
        // resplit and convert write md/ only: until index has run, the chapter at this address in book.json can be
        // another one than the index knows, and its text is not answered under this chapter's title.
        var file = BookManifestFile.TryRead(Path.Combine(directory, BookManifestFile.FileName))?.Chapters
            .FirstOrDefault(c => c.Ordinal == entry.Ordinal && c.SkipIndex && string.Equals(c.Title, entry.Title, StringComparison.Ordinal))?.RelativePath;
        if (file is null)
        {
            return [];
        }

        // book.json is a file people edit: a chapter path stays inside the book's folder.
        var path = Path.GetFullPath(Path.Combine(directory, file));
        if (!path.StartsWith(directory + Path.DirectorySeparatorChar, StringComparison.Ordinal) || !File.Exists(path))
        {
            return [];
        }

        var (_, body) = ChapterFrontMatter.Parse(await File.ReadAllTextAsync(path, cancellationToken).ConfigureAwait(false));
        return chunker.Chunk(book.Slug, entry.Ordinal, MarkdownSections.Parse(book.Title, entry.Title, body))
            .Where(c => c.Ordinal >= (fromChunk ?? 0) && c.Ordinal <= (toChunk ?? int.MaxValue))
            .Select(c => new ChunkRecord(c.Id, book.Slug, book.Title, entry.Ordinal, c.Ordinal, c.HeadingPath, c.Content, c.Tokens, entry.Title, entry.Number))
            .ToList();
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
