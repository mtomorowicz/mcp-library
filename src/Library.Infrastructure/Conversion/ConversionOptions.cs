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

    /// <summary>Recorded in PDF manifests. The conversion image sets it from the pinned pip version; a host install leaves it unknown.</summary>
    public string MarkerVersion { get; init; } = "unknown";

    [Range(1, 600)]
    public int ToolTimeoutMinutes { get; init; } = 60;
}
