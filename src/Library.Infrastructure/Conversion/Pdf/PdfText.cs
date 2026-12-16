using Library.Core.Text;
using Microsoft.Extensions.Logging;

namespace Library.Infrastructure.Conversion.Pdf;

/// <summary>The first pages of a PDF as plain text through pdftotext: enough for the ISBNs and the copyright year on the copyright page.</summary>
internal sealed partial class PdfText(ProcessRunner runner, ILogger<PdfText> logger)
{
    public const int Pages = 15;

    private int warned;

    public async Task<string?> ReadAsync(string pdftotextPath, string sourcePath, CancellationToken cancellationToken)
    {
        var tool = ToolLocator.Find(pdftotextPath);
        if (tool is null)
        {
            if (Interlocked.Exchange(ref warned, 1) == 0)
            {
                Log.NotFound(logger, pdftotextPath);
            }

            return null;
        }

        var result = await runner.RunAsync(tool, ["-l", Pages.ToString(System.Globalization.CultureInfo.InvariantCulture), "-enc", "UTF-8", sourcePath, "-"], null, TimeSpan.FromMinutes(2), cancellationToken).ConfigureAwait(false);
        if (!result.Succeeded)
        {
            Log.Failed(logger, sourcePath, result.ExitCode);
            return null;
        }

        return result.StandardOutput;
    }

    public static IReadOnlyList<string> Isbns(string? text) => text is null ? [] : Isbn.FindAll(text);

    /// <summary>
    /// The publication year: the latest four-digit year on a copyright line of the page that carries the ISBN. Other pages
    /// are ignored, because a preface or a quoted licence names years that are not the book's.
    /// </summary>
    public static int? CopyrightYear(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        var page = text.Split('\f').FirstOrDefault(p => Isbn.FindAll(p).Count > 0);
        if (page is null)
        {
            return null;
        }

        int? latest = null;
        foreach (System.Text.RegularExpressions.Match line in CopyrightLine().Matches(page))
        {
            foreach (System.Text.RegularExpressions.Match year in Year().Matches(line.Value))
            {
                var value = int.Parse(year.Value, System.Globalization.CultureInfo.InvariantCulture);
                latest = latest is null ? value : Math.Max(latest.Value, value);
            }
        }

        return latest;
    }

    [System.Text.RegularExpressions.GeneratedRegex(@"(?:©|\(c\)|copyright)[^\n]{0,120}", System.Text.RegularExpressions.RegexOptions.IgnoreCase)]
    private static partial System.Text.RegularExpressions.Regex CopyrightLine();

    [System.Text.RegularExpressions.GeneratedRegex(@"(?<!\d)(?:19|20)\d{2}(?!\d)")]
    private static partial System.Text.RegularExpressions.Regex Year();

    private static partial class Log
    {
        [LoggerMessage(Level = LogLevel.Warning, Message = "pdftotext not found (looked for '{Path}'); PDFs are identified by their Info dictionary only, so duplicates by ISBN are not caught")]
        public static partial void NotFound(ILogger logger, string path);

        [LoggerMessage(Level = LogLevel.Warning, Message = "pdftotext failed on {Source} with exit code {ExitCode}; identity falls back to the Info dictionary")]
        public static partial void Failed(ILogger logger, string source, int exitCode);
    }
}
