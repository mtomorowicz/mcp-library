using System.ComponentModel.DataAnnotations;

namespace Library.Infrastructure.Conversion;

public sealed record ConversionOptions
{
    public const string Section = "Conversion";

    /// <summary>Executable name or full path; resolved through PATH and the usual install locations when it is a bare name.</summary>
    [Required]
    public string PandocPath { get; init; } = "pandoc";

    [Required]
    public string MarkerPath { get; init; } = "marker_single";

    [Range(1, 600)]
    public int ToolTimeoutMinutes { get; init; } = 60;
}
