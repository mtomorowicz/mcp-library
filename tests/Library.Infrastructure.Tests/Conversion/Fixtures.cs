namespace Library.Infrastructure.Tests.Conversion;

internal static class Fixtures
{
    public static string Root { get; } = Locate();

    public static string Epub(string name) => Path.Combine(Root, "epub", name);

    private static string Locate()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null)
        {
            var candidate = Path.Combine(directory.FullName, "tests", "fixtures");
            if (Directory.Exists(candidate))
            {
                return candidate;
            }

            directory = directory.Parent;
        }

        throw new DirectoryNotFoundException("tests/fixtures not found above " + AppContext.BaseDirectory);
    }
}
