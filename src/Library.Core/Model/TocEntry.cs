namespace Library.Core.Model;

/// <param name="Ordinal">The chapter's address: what <c>read_section</c> and reader links take.</param>
/// <param name="Number">The number the book gives the chapter; null where it gives none (an appendix, an interlude).</param>
public sealed record TocEntry(int Ordinal, string Title, int Tokens, int ChunkCount, bool Skip, int? Number = null);
