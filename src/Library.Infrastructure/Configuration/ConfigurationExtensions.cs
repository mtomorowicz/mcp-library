using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Configuration.Memory;

namespace Library.Infrastructure.Configuration;

public static class ConfigurationExtensions
{
    /// <summary>Maps flat environment variables such as <c>PG_CONNECTION</c> onto configuration keys, lowest precedence.</summary>
    public static IConfigurationBuilder AddEnvironmentAliases(
        this IConfigurationBuilder builder,
        params ReadOnlySpan<(string Variable, string Key)> aliases)
    {
        var values = new Dictionary<string, string?>();
        foreach (var (variable, key) in aliases)
        {
            var value = Environment.GetEnvironmentVariable(variable);
            if (!string.IsNullOrWhiteSpace(value))
            {
                values[key] = value;
            }
        }

        // Inserted first so appsettings and explicit environment keys still win.
        builder.Sources.Insert(0, new MemoryConfigurationSource { InitialData = values });
        return builder;
    }
}
