using Library.Core.Abstractions;
using Library.Core.Model;
using Library.Infrastructure.Conversion.Epub;
using Microsoft.Extensions.Logging;

namespace Library.Infrastructure.Conversion;

public enum ConversionOutcome
{
    Converted,
    Unchanged,
    Unsupported,
    Failed,
}

public sealed record ConversionReport(string Source, ConversionOutcome Outcome, string? Slug, int Chapters, string? Error);

/// <summary>Drives <c>convert</c>: picks a converter per file, skips sources whose hash already has a manifest, never throws per file.</summary>
public sealed partial class LibraryConverter(IEnumerable<IConverter> converters, ILogger<LibraryConverter> logger)
{
    public async Task<IReadOnlyList<ConversionReport>> ConvertAsync(string pathOrDirectory, string markdownRoot, bool force, CancellationToken cancellationToken)
    {
        var sources = Directory.Exists(pathOrDirectory)
            ? Directory.EnumerateFiles(pathOrDirectory).Order(StringComparer.OrdinalIgnoreCase).ToList()
            : [pathOrDirectory];
        Directory.CreateDirectory(markdownRoot);

        var known = new Dictionary<string, BookManifest>(StringComparer.OrdinalIgnoreCase);
        if (!force)
        {
            // Two directories can carry the same source hash after a forced reconvert under a new slug or a copied folder.
            foreach (var (_, manifest) in BookManifestFile.Enumerate(markdownRoot))
            {
                if (!known.TryAdd(manifest.Book.SourceSha256, manifest))
                {
                    Log.DuplicateSource(logger, manifest.Book.Slug, known[manifest.Book.SourceSha256].Book.Slug);
                }
            }
        }

        var reports = new List<ConversionReport>();
        foreach (var source in sources)
        {
            reports.Add(await ConvertOneAsync(source, markdownRoot, known, cancellationToken).ConfigureAwait(false));
        }

        return reports;
    }

    private async Task<ConversionReport> ConvertOneAsync(string source, string markdownRoot, Dictionary<string, BookManifest> known, CancellationToken cancellationToken)
    {
        // Sniffing and hashing open the file too: a locked or half-copied source must be a Failed row, not a crash.
        // Anything a malformed book can throw (XML, format, argument, Win32 from a tool that will not start) is a Failed row as well.
        try
        {
            var format = FormatSniffer.Detect(source);
            var converter = converters.FirstOrDefault(c => c.Format == format);
            if (converter is null)
            {
                Log.Unsupported(logger, source, format);
                return new ConversionReport(source, ConversionOutcome.Unsupported, null, 0, $"no converter for {format}");
            }

            var sha256 = await EpubConverter.HashAsync(source, cancellationToken).ConfigureAwait(false);
            if (known.TryGetValue(sha256, out var existing))
            {
                Log.Unchanged(logger, source, existing.Book.Slug);
                return new ConversionReport(source, ConversionOutcome.Unchanged, existing.Book.Slug, existing.Chapters.Count, null);
            }

            Log.Converting(logger, source, format);
            var result = await converter.ConvertAsync(source, markdownRoot, cancellationToken).ConfigureAwait(false);
            known[sha256] = result.Manifest;
            return new ConversionReport(source, ConversionOutcome.Converted, result.Manifest.Book.Slug, result.Manifest.Chapters.Count, null);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Log.Failed(logger, ex, source);
            return new ConversionReport(source, ConversionOutcome.Failed, null, 0, $"{ex.GetType().Name}: {ex.Message}");
        }
    }

    private static partial class Log
    {
        [LoggerMessage(Level = LogLevel.Information, Message = "Converting {Source} ({Format})")]
        public static partial void Converting(ILogger logger, string source, BookFormat format);

        [LoggerMessage(Level = LogLevel.Information, Message = "{Source}: unchanged, already converted as {Slug}")]
        public static partial void Unchanged(ILogger logger, string source, string slug);

        [LoggerMessage(Level = LogLevel.Warning, Message = "{Source}: unsupported format {Format}")]
        public static partial void Unsupported(ILogger logger, string source, BookFormat format);

        [LoggerMessage(Level = LogLevel.Error, Message = "{Source}: conversion failed")]
        public static partial void Failed(ILogger logger, Exception exception, string source);

        [LoggerMessage(Level = LogLevel.Warning, Message = "{Slug} has the same source hash as {Other}; the first one found is used")]
        public static partial void DuplicateSource(ILogger logger, string slug, string other);
    }
}
