namespace Library.Core.Chunking;

/// <summary>Heading tree of one chapter file; the chunker's input.</summary>
public sealed record ChapterDocument(string BookTitle, string ChapterTitle, IReadOnlyList<Section> Sections);

/// <param name="Level">Heading level 1 to 3.</param>
/// <param name="Body">Markdown between this heading and its first child heading.</param>
public sealed record Section(int Level, string Heading, string Body, IReadOnlyList<Section> Children);
