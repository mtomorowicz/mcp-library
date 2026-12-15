using Library.Core.Model;

namespace Library.Core.Chunking;

public interface IChunker
{
    /// <summary>Bumped whenever boundaries can change; stored on the book row and part of every chunk id.</summary>
    int Version { get; }

    IReadOnlyList<Chunk> Chunk(string bookSlug, int chapterOrdinal, ChapterDocument chapter);
}
