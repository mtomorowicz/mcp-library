using System.ComponentModel.DataAnnotations;

namespace Library.Infrastructure.Mdns;

public sealed record MdnsOptions
{
    public const string Section = "Mdns";

    /// <summary>The name answered over mDNS: one label and <c>.local</c>, which is the only domain mDNS is for.</summary>
    [Required(ErrorMessage = "LIBRARY_HOSTNAME is not set")]
    [RegularExpression(@"^(?i)[a-z0-9]([a-z0-9-]{0,61}[a-z0-9])?\.local\.?$", ErrorMessage = "LIBRARY_HOSTNAME must be one label and .local, such as mcp-library.local")]
    public string Hostname { get; init; } = "";

    /// <summary>The IPv4 address to answer with. Empty, 0.0.0.0 or not IPv4: the host's own address on the querier's network.</summary>
    public string? Address { get; init; }

    /// <summary>mDNS lives on 5353; another port exists for tests only.</summary>
    [Range(1, 65535)]
    public int Port { get; init; } = 5353;
}
