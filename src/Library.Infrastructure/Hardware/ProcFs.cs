using System.Globalization;

namespace Library.Infrastructure.Hardware;

/// <summary>
/// CPU and memory of the whole machine: inside a container <c>/proc</c> still shows the host's. With Docker Desktop the host is
/// its Linux virtual machine. Elsewhere there is no <c>/proc</c>, and every figure is null.
/// </summary>
internal sealed class ProcFs(string root = "/proc")
{
    private CpuTime? last;

    public (int? CpuPercent, int? MemoryTotalMb, int? MemoryUsedMb) Read()
    {
        var now = ParseCpu(ReadFile("stat"));
        var percent = Percent(last, now);
        last = now ?? last;
        var (total, used) = ParseMemory(ReadFile("meminfo"));
        return (percent, total, used);
    }

    /// <summary>The first line counts the ticks since boot: user nice system idle iowait irq softirq steal; guest time is part of user.</summary>
    internal static CpuTime? ParseCpu(string stat)
    {
        var fields = stat.Split('\n', 2)[0].Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (fields.Length < 9 || fields[0] != "cpu")
        {
            return null;
        }

        var ticks = new long[8];
        for (var i = 0; i < ticks.Length; i++)
        {
            if (!long.TryParse(fields[i + 1], NumberStyles.None, CultureInfo.InvariantCulture, out ticks[i]))
            {
                return null;
            }
        }

        var total = ticks.Sum();
        return new CpuTime(total - ticks[3] - ticks[4], total);
    }

    internal static int? Percent(CpuTime? before, CpuTime? after) =>
        before is { } b && after is { } a && a.Total > b.Total ? (int)Math.Round(100d * Math.Clamp(a.Busy - b.Busy, 0, a.Total - b.Total) / (a.Total - b.Total)) : null;

    internal static (int? TotalMb, int? UsedMb) ParseMemory(string meminfo)
    {
        long? Kilobytes(string name) => meminfo.Split('\n')
            .Where(line => line.StartsWith(name + ":", StringComparison.Ordinal))
            .Select(line => line.Split(' ', StringSplitOptions.RemoveEmptyEntries))
            .Where(f => f.Length > 1)
            .Select(f => long.TryParse(f[1], NumberStyles.None, CultureInfo.InvariantCulture, out var value) ? value : (long?)null)
            .FirstOrDefault();
        return Kilobytes("MemTotal") is { } total && Kilobytes("MemAvailable") is { } available
            ? ((int)(total / 1024), (int)((total - available) / 1024))
            : (null, null);
    }

    private string ReadFile(string name)
    {
        try
        {
            return File.ReadAllText(Path.Combine(root, name));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return "";
        }
    }

    internal readonly record struct CpuTime(long Busy, long Total);
}
