using Library.Core.Text;
using Microsoft.Extensions.Logging;

namespace Library.Infrastructure.Conversion.Pdf;

/// <summary>The first pages of a PDF as plain text through pdftotext: enough for the ISBNs on the copyright page and a title when the Info dictionary has none.</summary>
internal sealed partial class PdfText(ProcessRunner runner, ILogger<PdfText> logger)
{
    public const int Pages = 15;
    private const int TitleMaxLength = 120;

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

    /// <summary>The first line of the first page that reads like a title: a few words, not a publisher or web address.</summary>
    public static string? GuessTitle(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        var firstPage = text.Split('\f', 2)[0];
        foreach (var raw in firstPage.Split('\n'))
        {
            var line = raw.Trim();
            if (line.Length < 4 || !line.Any(char.IsLetter) || Boilerplate().IsMatch(line))
            {
                continue;
            }

            if (line.Length > TitleMaxLength)
            {
                var cut = line.LastIndexOf(' ', TitleMaxLength);
                line = line[..(cut > 0 ? cut : TitleMaxLength)];
            }

            return line.Split(' ', StringSplitOptions.RemoveEmptyEntries).Length >= 2 ? line : null;
        }

        return null;
    }

    public static IReadOnlyList<string> Isbns(string? text) => text is null ? [] : Isbn.FindAll(text);

    [System.Text.RegularExpressions.GeneratedRegex(@"^(wiley|manning|o'reilly|packt|apress|springer|pearson|copyright|©|www\.|https?://|isbn|\d+$|page \d+|[ivxlc]+$)", System.Text.RegularExpressions.RegexOptions.IgnoreCase)]
    private static partial System.Text.RegularExpressions.Regex Boilerplate();

    private static partial class Log
    {
        [LoggerMessage(Level = LogLevel.Warning, Message = "pdftotext not found (looked for '{Path}'); PDFs are identified by their Info dictionary only, so duplicates by ISBN are not caught")]
        public static partial void NotFound(ILogger logger, string path);

        [LoggerMessage(Level = LogLevel.Warning, Message = "pdftotext failed on {Source} with exit code {ExitCode}; identity falls back to the Info dictionary")]
        public static partial void Failed(ILogger logger, string source, int exitCode);
    }
}
