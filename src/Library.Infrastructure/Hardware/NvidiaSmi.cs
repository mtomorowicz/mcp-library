using System.ComponentModel;
using System.Globalization;
using Library.Core.Model;
using Library.Infrastructure.Conversion;
using Microsoft.Extensions.Logging;

namespace Library.Infrastructure.Hardware;

internal sealed partial class NvidiaSmi(ProcessRunner runner, ILogger<NvidiaSmi> logger, string tool = "nvidia-smi")
{
    private static readonly string[] Arguments =
    [
        "--query-gpu=index,uuid,name,memory.total,memory.used,utilization.gpu,temperature.gpu",
        "--format=csv,noheader,nounits",
    ];

    /// <summary>Short, because the worker's heartbeat waits for it.</summary>
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(5);

    private string? lastProblem;

    /// <summary>Never fails for want of a GPU or a driver: the list is empty then.</summary>
    public async Task<IReadOnlyList<Gpu>> ReadAsync(CancellationToken cancellationToken)
    {
        IReadOnlyList<Gpu> gpus = [];
        string? problem = null;
        if (ToolLocator.Find(tool) is not { } path)
        {
            problem = $"{tool} not found";
        }
        else
        {
            try
            {
                var result = await runner.RunAsync(path, Arguments, null, Timeout, cancellationToken).ConfigureAwait(false);
                // With a broken driver it explains itself on standard output.
                gpus = result.Succeeded ? Parse(result.StandardOutput) : [];
                problem = result.Succeeded ? null : $"exit code {result.ExitCode}: {result.StandardOutput.Trim()} {result.StandardError.Trim()}";
            }
            catch (Exception ex) when (ex is ToolException or Win32Exception)
            {
                problem = ex.Message;
            }
        }

        // It runs every few seconds, so only a change is worth a line.
        if (problem is not null && problem != lastProblem)
        {
            Log.NoGpu(logger, problem);
        }

        lastProblem = problem;
        return gpus;
    }

    /// <summary>One card per line; a line that is not one is skipped.</summary>
    internal static IReadOnlyList<Gpu> Parse(string output)
    {
        var gpus = new List<Gpu>();
        foreach (var line in output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var fields = line.Split(',', StringSplitOptions.TrimEntries);
            if (fields.Length == 7 && int.TryParse(fields[0], NumberStyles.None, CultureInfo.InvariantCulture, out var index))
            {
                gpus.Add(new Gpu(index, fields[1], fields[2], Figure(fields[3]), Figure(fields[4]), Figure(fields[5]), Figure(fields[6])));
            }
        }

        return gpus;
    }

    /// <summary>Some drivers give decimals; "[N/A]" and the like stand for a figure the card does not have.</summary>
    private static int? Figure(string text) =>
        decimal.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var value) && value is >= 0 and < int.MaxValue ? (int)Math.Round(value) : null;

    private static partial class Log
    {
        [LoggerMessage(Level = LogLevel.Information, Message = "No GPU visible: {Reason}")]
        public static partial void NoGpu(ILogger logger, string reason);
    }
}
