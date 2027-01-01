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

    /// <summary>poppler's pdftotext, used only to read a PDF's first pages for ISBNs and a title before conversion; without it a PDF is identified by its Info dictionary alone.</summary>
    public string PdftotextPath { get; init; } = "pdftotext";

    /// <summary>Recorded in PDF manifests. The conversion image sets it from the pinned pip version; a host install leaves it unknown.</summary>
    public string MarkerVersion { get; init; } = "unknown";

    [Range(1, 600)]
    public int ToolTimeoutMinutes { get; init; } = 60;

    /// <summary>The time one EPUB may take; an ordinary book takes seconds. A PDF is bounded by <see cref="ToolTimeoutMinutes"/>.</summary>
    [Range(1, 600)]
    public int EpubTimeoutMinutes { get; init; } = 30;

    /// <summary>The most an EPUB may unpack to. The upload limit bounds the file, not what a zip of that size can hold.</summary>
    [Range(1, 1_000_000)]
    public int MaxUnpackedMb { get; init; } = 2048;

    /// <summary>
    /// EPUBs converted at once; pandoc is single-threaded and I/O-light, so several in parallel use the cores. Measured on the
    /// 64-core server with 50 EPUBs: 4 → about 92 s, 8 → 60 s, 16 → 44 s. PDFs always run one at a time because marker owns the GPU.
    /// </summary>
    [Range(1, 32)]
    public int Parallelism { get; init; } = 8;
}
