namespace Library.Infrastructure.Conversion;

/// <summary>Finds a converter executable: an explicit path, PATH, then the per-user install folders the installers use.</summary>
public static class ToolLocator
{
    public static string? Find(string nameOrPath)
    {
        if (Path.IsPathRooted(nameOrPath))
        {
            return File.Exists(nameOrPath) ? nameOrPath : null;
        }

        var candidates = new List<string> { nameOrPath };
        if (OperatingSystem.IsWindows() && !nameOrPath.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
        {
            candidates.Add(nameOrPath + ".exe");
        }

        var directories = (Environment.GetEnvironmentVariable("PATH") ?? "")
            .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)
            .ToList();
        var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if (localAppData.Length > 0)
        {
            directories.Add(Path.Combine(localAppData, "Pandoc"));
            directories.Add(Path.Combine(localAppData, "Programs", "Python", "Scripts"));
        }

        directories.Add("/usr/local/bin");
        directories.Add("/usr/bin");
        directories.Add("/opt/conda/bin");

        foreach (var directory in directories)
        {
            foreach (var candidate in candidates)
            {
                var full = Path.Combine(directory, candidate);
                if (File.Exists(full))
                {
                    return full;
                }
            }
        }

        return null;
    }
}
