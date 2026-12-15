using System.ComponentModel.DataAnnotations;

namespace Library.Core.Chunking;

/// <summary>Changing any value changes chunk boundaries, so the chunker version must be bumped with it.</summary>
public sealed record ChunkingOptions
{
    public const string Section = "Chunking";

    [Range(100, 4000)]
    public int TargetTokens { get; init; } = 600;

    [Range(200, 8000)]
    public int MaxTokens { get; init; } = 1000;

    [Range(1, 1000)]
    public int MinTokens { get; init; } = 120;

    [Range(0, 50)]
    public int OverlapPercent { get; init; } = 15;
}
