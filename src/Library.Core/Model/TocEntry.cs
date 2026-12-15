namespace Library.Core.Model;

public sealed record TocEntry(int Ordinal, string Title, int Tokens, int ChunkCount, bool Skip);
