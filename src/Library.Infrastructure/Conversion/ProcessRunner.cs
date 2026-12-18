using System.Diagnostics;
using System.Text;
using Microsoft.Extensions.Logging;

namespace Library.Infrastructure.Conversion;

public sealed record ProcessResult(string FileName, int ExitCode, string StandardOutput, string StandardError)
{
    public bool Succeeded => ExitCode == 0;

    public ProcessResult EnsureSuccess()
    {
        if (!Succeeded)
        {
            var tail = StandardError.Length > 2000 ? StandardError[^2000..] : StandardError;
            throw new ToolException($"{FileName} exited with code {ExitCode}: {tail}");
        }

        return this;
    }
}

public sealed class ToolException(string message) : Exception(message);

/// <summary>Runs external converters with captured output and a hard timeout; the only place that starts processes.</summary>
public sealed partial class ProcessRunner(ILogger<ProcessRunner> logger)
{
    public async Task<ProcessResult> RunAsync(
        string fileName,
        IReadOnlyList<string> arguments,
        string? workingDirectory,
        TimeSpan timeout,
        CancellationToken cancellationToken)
    {
        var start = new ProcessStartInfo(fileName)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
            WorkingDirectory = workingDirectory ?? Environment.CurrentDirectory,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };
        foreach (var argument in arguments)
        {
            start.ArgumentList.Add(argument);
        }

        if (logger.IsEnabled(LogLevel.Debug))
        {
            var joined = string.Join(' ', arguments);
            Log.Starting(logger, fileName, joined);
        }

        using var process = new Process { StartInfo = start };
        process.Start();

        using var timeoutSource = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutSource.CancelAfter(timeout);

        var stdout = process.StandardOutput.ReadToEndAsync(timeoutSource.Token);
        var stderr = process.StandardError.ReadToEndAsync(timeoutSource.Token);
        try
        {
            await process.WaitForExitAsync(timeoutSource.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            TryKill(process);
            if (cancellationToken.IsCancellationRequested)
            {
                throw;
            }

            throw new ToolException($"{fileName} did not finish within {(timeout.TotalMinutes >= 1 ? $"{timeout.TotalMinutes:F0} minutes" : $"{timeout.TotalSeconds:F0} seconds")}");
        }

        var result = new ProcessResult(fileName, process.ExitCode, await stdout.ConfigureAwait(false), await stderr.ConfigureAwait(false));
        Log.Finished(logger, fileName, result.ExitCode);
        return result;
    }

    /// <summary>True when the tool answers <c>--version</c>; converters use it to report a clear "not installed" instead of a crash.</summary>
    public async Task<bool> IsAvailableAsync(string fileName, CancellationToken cancellationToken)
    {
        try
        {
            var result = await RunAsync(fileName, ["--version"], null, TimeSpan.FromSeconds(30), cancellationToken).ConfigureAwait(false);
            return result.Succeeded;
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or ToolException or FileNotFoundException)
        {
            return false;
        }
    }

    private static void TryKill(Process process)
    {
        try
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
            }
        }
        catch (InvalidOperationException)
        {
            // Already gone.
        }
    }

    private static partial class Log
    {
        [LoggerMessage(Level = LogLevel.Debug, Message = "Running {Tool} {Arguments}")]
        public static partial void Starting(ILogger logger, string tool, string arguments);

        [LoggerMessage(Level = LogLevel.Debug, Message = "{Tool} exited with {ExitCode}")]
        public static partial void Finished(ILogger logger, string tool, int exitCode);
    }
}
