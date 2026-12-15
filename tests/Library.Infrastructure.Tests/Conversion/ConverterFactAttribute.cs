using Library.Infrastructure.Conversion;

namespace Library.Infrastructure.Tests.Conversion;

/// <summary>A fact that needs an external converter on this machine; skipped with the tool's name when it is absent.</summary>
[AttributeUsage(AttributeTargets.Method)]
public sealed class ConverterFactAttribute : FactAttribute
{
    public ConverterFactAttribute(string tool)
    {
        if (ToolLocator.Find(tool) is null)
        {
            Skip = $"{tool} is not installed on this machine";
        }
    }
}
