using System.Reflection;

namespace Library.Mcp.Hosting;

internal static class ReleaseVersion
{
    /// <summary>The version the image was built with, suffix included; the SDK appends the commit after a plus sign.</summary>
    public static string Current { get; } =
        typeof(ReleaseVersion).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()!.InformationalVersion.Split('+')[0];
}
