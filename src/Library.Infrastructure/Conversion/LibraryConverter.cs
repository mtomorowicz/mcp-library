using Library.Core.Abstractions;
using Library.Core.Model;
using Library.Core.Text;
using Library.Infrastructure.Conversion.Epub;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Library.Infrastructure.Conversion;

public enum ConversionOutcome
{
    Converted,
    Unchanged,
    Duplicate,
    Planned,
    NeedsMetadata,
    Unsupported,
    Failed,
}

/// <param name="Note">What happened beyond the outcome: the slug a duplicate repeats, the PDF an EPUB replaced, or the slug a dry run would write.</param>
/// <param name="Warnings">What this conversion dropped or guessed; null for a file that was not converted in this run.</param>
public sealed record ConversionReport(string Source, ConversionOutcome Outcome, string? Slug, int Chapters, string? Error, string? Note = null, IReadOnlyList<string>? Warnings = null);

/// <summary>
/// Drives <c>convert</c>. Every source is hashed and probed first (cheap, sequential), so an unchanged file is skipped and a
/// second copy of a book already on the shelf is reported as a duplicate before any tool runs; an EPUB of a book held as a
/// PDF replaces it under the same slug, because the EPUB conversion is the better one. EPUBs are then converted a few at
/// a time, PDFs one at a time. Nothing a single file does can fail the run.
/// </summary>
public sealed partial class LibraryConverter(IEnumerable<IConverter> converters, IOptions<ConversionOptions> options, ILogger<LibraryConverter> logger)
{
    public Task<IReadOnlyList<ConversionReport>> ConvertAsync(string pathOrDirectory, string markdownRoot, bool force, CancellationToken cancellationToken) =>
        ConvertAsync(pathOrDirectory, markdownRoot, force, dryRun: false, overrides: null, cancellationToken);

    public Task<IReadOnlyList<ConversionReport>> ConvertAsync(string pathOrDirectory, string markdownRoot, bool force, bool dryRun, CancellationToken cancellationToken) =>
        ConvertAsync(pathOrDirectory, markdownRoot, force, dryRun, overrides: null, cancellationToken);

    public Task<IReadOnlyList<ConversionReport>> ConvertAsync(string pathOrDirectory, string markdownRoot, bool force, bool dryRun, BookOverrides? overrides, CancellationToken cancellationToken)
    {
        if (overrides is not null && Directory.Exists(pathOrDirectory))
        {
            throw new ArgumentException("Overrides apply to one file, not to a directory", nameof(overrides));
        }

        return ConvertAsync(Directory.Exists(pathOrDirectory) ? SourcesIn(pathOrDirectory) : [pathOrDirectory], markdownRoot, force, dryRun, overrides, progress: null, cancellationToken);
    }

    /// <summary>The files a run over a folder takes; subfolders such as <c>raw/.incoming</c> are not books.</summary>
    public static IReadOnlyList<string> SourcesIn(string directory) =>
        Directory.EnumerateFiles(directory).Order(StringComparer.OrdinalIgnoreCase).ToList();

    /// <param name="dryRun">Plan only: every file is hashed and probed and reported, but nothing is converted or written.</param>
    /// <param name="overrides">Slug, title or authors fixed by hand; only for a single file, whose own metadata they replace.</param>
    /// <param name="progress">Called with a source and null when its conversion starts, and with its report when it is done; from several threads.</param>
    public async Task<IReadOnlyList<ConversionReport>> ConvertAsync(
        IReadOnlyList<string> sources, string markdownRoot, bool force, bool dryRun, BookOverrides? overrides, Action<string, ConversionReport?>? progress, CancellationToken cancellationToken)
    {
        if (overrides is not null && sources.Count != 1)
        {
            throw new ArgumentException("Overrides apply to one file", nameof(overrides));
        }

        Directory.CreateDirectory(markdownRoot);

        // With force nothing on the shelf makes a file unchanged or a duplicate, but a file that is on the shelf
        // still goes back to its own folder: that is looked up by hash whether forced or not.
        var manifests = BookManifestFile.Enumerate(markdownRoot).Select(e => e.Manifest).ToList();
        IReadOnlyList<BookManifest> shelf = force ? [] : manifests;
        var bySha = new Dictionary<string, BookManifest>(StringComparer.OrdinalIgnoreCase);
        foreach (var manifest in manifests)
        {
            // Two directories can carry the same source hash after a forced reconvert under a new slug or a copied folder.
            if (!bySha.TryAdd(manifest.Book.SourceSha256, manifest))
            {
                Log.DuplicateSource(logger, manifest.Book.Slug, bySha[manifest.Book.SourceSha256].Book.Slug);
            }
        }

        var reports = new ConversionReport?[sources.Count];
        var planned = new List<Plan>();
        for (var i = 0; i < sources.Count; i++)
        {
            var (report, plan) = await PlanAsync(i, sources[i], markdownRoot, force, bySha, shelf, planned, overrides, cancellationToken).ConfigureAwait(false);
            if (plan is not null)
            {
                planned.Add(plan);
            }
            else
            {
                reports[i] = report;
                progress?.Invoke(sources[i], report);
            }
        }

        if (dryRun)
        {
            foreach (var plan in planned)
            {
                reports[plan.Index] = new ConversionReport(plan.Source, ConversionOutcome.Planned, plan.Slug, 0, null, plan.Note ?? $"would convert as {plan.Slug}");
            }

            return reports.Select(r => r!).ToList();
        }

        var epubs = planned.Where(p => p.Converter.Format == BookFormat.Epub).ToList();
        var parallel = new ParallelOptions { MaxDegreeOfParallelism = options.Value.Parallelism, CancellationToken = cancellationToken };
        await Parallel.ForEachAsync(epubs, parallel, async (plan, ct) => reports[plan.Index] = await RunAsync(plan, markdownRoot, progress, ct).ConfigureAwait(false)).ConfigureAwait(false);
        foreach (var plan in planned.Where(p => p.Converter.Format != BookFormat.Epub))
        {
            reports[plan.Index] = await RunAsync(plan, markdownRoot, progress, cancellationToken).ConfigureAwait(false);
        }

        return reports.Select(r => r!).ToList();
    }

    private async Task<(ConversionReport? Report, Plan? Plan)> PlanAsync(
        int index, string source, string markdownRoot, bool force, Dictionary<string, BookManifest> bySha, IReadOnlyList<BookManifest> shelf, List<Plan> planned, BookOverrides? overrides, CancellationToken cancellationToken)
    {
        // Sniffing, hashing and probing open the file: a locked or half-copied source must be a Failed row, not a crash.
        try
        {
            var format = FormatSniffer.Detect(source);
            var converter = converters.FirstOrDefault(c => c.Format == format);
            if (converter is null)
            {
                Log.Unsupported(logger, source, format);
                return (new ConversionReport(source, ConversionOutcome.Unsupported, null, 0, $"no converter for {format}"), null);
            }

            var sha256 = await EpubConverter.HashAsync(source, cancellationToken).ConfigureAwait(false);
            if (overrides?.Slug is { } given && SlugProblem(markdownRoot, given, sha256) is { } problem)
            {
                Log.SlugRefused(logger, source, problem);
                return (new ConversionReport(source, ConversionOutcome.Failed, null, 0, problem), null);
            }

            if (!force && bySha.TryGetValue(sha256, out var existing))
            {
                Log.Unchanged(logger, source, existing.Book.Slug);
                return (new ConversionReport(source, ConversionOutcome.Unchanged, existing.Book.Slug, existing.Chapters.Count, null), null);
            }

            var probe = await converter.ProbeAsync(source, cancellationToken).ConfigureAwait(false);
            var title = overrides?.Title ?? probe.Title;
            if (title is null)
            {
                Log.NeedsMetadata(logger, source);
                return (new ConversionReport(source, ConversionOutcome.NeedsMetadata, null, 0, null, "no ISBN and no title in the file; convert it alone with --title, --author and --slug"), null);
            }

            var authors = overrides?.Authors ?? probe.Authors;
            var identity = BookIdentity.FromAll(title, authors, probe.Isbns);

            var earlier = planned.FirstOrDefault(p => p.Identity.IsSameBookAs(identity));
            if (earlier is not null)
            {
                Log.Duplicate(logger, source, earlier.Source);
                return (new ConversionReport(source, ConversionOutcome.Duplicate, earlier.Slug, 0, null, $"duplicate of {Path.GetFileName(earlier.Source)}"), null);
            }

            var same = shelf.FirstOrDefault(m => BookIdentity.From(m.Book.Title, m.Book.Authors, m.Book.Isbn).IsSameBookAs(identity));
            if (same is not null && !(format == BookFormat.Epub && same.Format == BookFormat.Pdf))
            {
                Log.Duplicate(logger, source, same.Book.Slug);
                return (new ConversionReport(source, ConversionOutcome.Duplicate, same.Book.Slug, same.Chapters.Count, null, $"duplicate of {same.Book.Slug}"), null);
            }

            // Slugs are fixed here, before the parallel phase, so two new books with one title cannot race for a
            // directory. The next free one is looked for on the disk and among this run's books together: a number
            // free in the run can belong to a third book on the shelf, whose folder the conversion would replace.
            var taken = planned.Select(p => p.Slug).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var slug = overrides?.Slug ?? same?.Book.Slug ?? (bySha.TryGetValue(sha256, out var held) ? held.Book.Slug : Slugger.Unique(markdownRoot, title, sha256, taken));

            return (null, new Plan(index, source, converter, sha256, identity, slug, same is null ? null : $"replaces the PDF {same.Book.Slug}", new BookOverrides(slug, overrides?.Title, overrides?.Authors)));
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Log.Failed(logger, ex, source);
            return (new ConversionReport(source, ConversionOutcome.Failed, null, 0, $"{ex.GetType().Name}: {ex.Message}"), null);
        }
    }

    /// <summary>
    /// A slug given by hand becomes a folder name that is replaced whole, so it must be a slug ("../raw" is a folder
    /// too) and must not be the folder of another book.
    /// </summary>
    private static string? SlugProblem(string markdownRoot, string slug, string sha256)
    {
        if (!Slugger.IsSlug(slug))
        {
            return $"'{slug}' is not a slug: use lower-case letters, digits and single dashes";
        }

        var manifest = Path.Combine(markdownRoot, slug, BookManifestFile.FileName);
        if (!File.Exists(manifest))
        {
            return null;
        }

        var holder = BookManifestFile.TryRead(manifest);
        if (holder is null)
        {
            return $"The folder '{slug}' holds a book whose book.json cannot be read; repair or remove it first, or give another slug";
        }

        return string.Equals(holder.Book.SourceSha256, sha256, StringComparison.OrdinalIgnoreCase)
            ? null
            : $"The slug '{slug}' belongs to '{holder.Book.Title}'; remove that book first or give another slug";
    }

    private async Task<ConversionReport> RunAsync(Plan plan, string markdownRoot, Action<string, ConversionReport?>? progress, CancellationToken cancellationToken)
    {
        progress?.Invoke(plan.Source, null);
        var report = await ConvertOneAsync(plan, markdownRoot, cancellationToken).ConfigureAwait(false);
        progress?.Invoke(plan.Source, report);
        return report;
    }

    private async Task<ConversionReport> ConvertOneAsync(Plan plan, string markdownRoot, CancellationToken cancellationToken)
    {
        // Anything a malformed book can throw (XML, format, argument, Win32 from a tool that will not start) is a Failed row.
        try
        {
            Log.Converting(logger, plan.Source, plan.Converter.Format);
            var result = await plan.Converter.ConvertAsync(plan.Source, markdownRoot, plan.Overrides, cancellationToken).ConfigureAwait(false);
            return new ConversionReport(plan.Source, ConversionOutcome.Converted, result.Manifest.Book.Slug, result.Manifest.Chapters.Count, null, plan.Note, result.Manifest.Warnings);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Log.Failed(logger, ex, plan.Source);
            return new ConversionReport(plan.Source, ConversionOutcome.Failed, null, 0, $"{ex.GetType().Name}: {ex.Message}");
        }
    }

    private sealed record Plan(int Index, string Source, IConverter Converter, string Sha256, BookIdentity Identity, string Slug, string? Note, BookOverrides Overrides);

    private static partial class Log
    {
        [LoggerMessage(Level = LogLevel.Information, Message = "Converting {Source} ({Format})")]
        public static partial void Converting(ILogger logger, string source, BookFormat format);

        [LoggerMessage(Level = LogLevel.Information, Message = "{Source}: unchanged, already converted as {Slug}")]
        public static partial void Unchanged(ILogger logger, string source, string slug);

        [LoggerMessage(Level = LogLevel.Warning, Message = "{Source}: the same book as {Other}; skipped")]
        public static partial void Duplicate(ILogger logger, string source, string other);

        [LoggerMessage(Level = LogLevel.Warning, Message = "{Source}: no ISBN and no title in the file; skipped until --title, --author and --slug are given for it")]
        public static partial void NeedsMetadata(ILogger logger, string source);

        [LoggerMessage(Level = LogLevel.Warning, Message = "{Source}: not converted. {Problem}")]
        public static partial void SlugRefused(ILogger logger, string source, string problem);

        [LoggerMessage(Level = LogLevel.Warning, Message = "{Source}: unsupported format {Format}")]
        public static partial void Unsupported(ILogger logger, string source, BookFormat format);

        [LoggerMessage(Level = LogLevel.Error, Message = "{Source}: conversion failed")]
        public static partial void Failed(ILogger logger, Exception exception, string source);

        [LoggerMessage(Level = LogLevel.Warning, Message = "{Slug} has the same source hash as {Other}; the first one found is used")]
        public static partial void DuplicateSource(ILogger logger, string slug, string other);
    }
}
