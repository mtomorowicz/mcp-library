using Library.Infrastructure.Conversion;

namespace Library.Infrastructure.Tests.Conversion;

/// <summary>
/// A fact that needs an external converter on this machine; skipped with the tool's name when it is absent.
/// Where the tool has to be there, as on the CI runner that installs it, LIBRARY_TEST_REQUIRED_TOOLS names it
/// ("pandoc,pdftotext") and the test runs and fails without it: a skipped test would pass for an install that broke.
/// </summary>
[AttributeUsage(AttributeTargets.Method)]
public sealed class ConverterFactAttribute : FactAttribute
{
    public const string RequiredTools = "LIBRARY_TEST_REQUIRED_TOOLS";

    public ConverterFactAttribute(string tool)
    {
        if (ToolLocator.Find(tool) is null && !IsRequired(tool, Environment.GetEnvironmentVariable(RequiredTools)))
        {
            Skip = $"{tool} is not installed on this machine";
        }
    }

    internal static bool IsRequired(string tool, string? required) =>
        (required ?? "").Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).Contains(tool, StringComparer.OrdinalIgnoreCase);
}
