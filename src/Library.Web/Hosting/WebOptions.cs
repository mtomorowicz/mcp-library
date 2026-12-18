using System.ComponentModel.DataAnnotations;

namespace Library.Web.Hosting;

public sealed record WebOptions
{
    public const string Section = "Web";

    /// <summary>The one password of the UI. Set through WEB_PASSWORD; never in appsettings.</summary>
    [Required(ErrorMessage = "Set WEB_PASSWORD"), MinLength(10, ErrorMessage = "WEB_PASSWORD must have at least 10 characters")]
    public string Password { get; init; } = "";

    /// <summary>Largest file the upload accepts; a batch may hold any number of them.</summary>
    [Range(1, 10240)]
    public int MaxUploadMb { get; init; } = 500;

    /// <summary>Shown on the Status page as part of the command that registers the MCP server; from LIBRARY_TOKEN.</summary>
    public string? McpToken { get; init; }

    /// <summary>Port of the MCP server on the host, for the same command.</summary>
    [Range(1, 65535)]
    public int McpPort { get; init; } = 8321;

    /// <summary>The GPU setting of the model servers, as Compose passes it to them; the Status page marks the card whose UUID it is.</summary>
    public string? ModelGpu { get; init; }

    /// <summary>The one address whose forwarded headers count; set by the proxy override, empty without it.</summary>
    public string? ProxyAddress { get; init; }
}
