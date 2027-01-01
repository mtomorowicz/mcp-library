namespace Library.Core.Model;

/// <summary>The retrieval unit as produced by the chunker, before an embedding is attached.</summary>
/// <param name="Id">Stable address: sha256 of book, chapter, ordinal and chunker version. Does not change when text changes.</param>
/// <param name="ContentSha256">Hash of <paramref name="EmbedText"/>; the index diff uses it to detect changed text.</param>
public sealed record Chunk(
    string Id,
    int Ordinal,
    string HeadingPath,
    string Content,
    string EmbedText,
    int Tokens,
    string ContentSha256);

public sealed record EmbeddedChunk(Chunk Chunk, ReadOnlyMemory<float> Embedding);

/// <summary>A chunk as read back from the store, with its book and chapter coordinates.</summary>
public sealed record ChunkRecord(
    string Id,
    string Book,
    string BookTitle,
    int Chapter,
    int Ordinal,
    string HeadingPath,
    string Content,
    int Tokens,
    string ChapterTitle,
    int? ChapterNumber);
