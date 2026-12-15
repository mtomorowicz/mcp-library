namespace Library.Core.Model;

/// <param name="Path">Relative to the data root's <c>md/</c> directory, forward slashes only.</param>
public sealed record Chapter(int Id, int BookId, int Ordinal, string Title, string Path, int Tokens, bool Skip);
