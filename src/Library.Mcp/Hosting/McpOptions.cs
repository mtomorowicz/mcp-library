using System.ComponentModel.DataAnnotations;

namespace Library.Mcp.Hosting;

public sealed record McpOptions
{
    public const string Section = "Mcp";

    /// <summary>Every request to /mcp must carry this as a Bearer token. Set through LIBRARY_TOKEN; never in appsettings.</summary>
    [Required, MinLength(16)]
    public string BearerToken { get; init; } = "";

    /// <summary>Relative to the data root. Served by library://index when present; the book list is rendered otherwise.</summary>
    [Required]
    public string IndexFile { get; init; } = "index/INDEX.md";

    /// <summary>The one address whose forwarded headers count; set by the proxy override, empty without it.</summary>
    public string? ProxyAddress { get; init; }
}
