using Library.Core.Model;
using Library.Infrastructure.Conversion;
using Library.Infrastructure.Indexing;

namespace Library.Infrastructure.Pipeline;

/// <summary>Follows each source file through the stages, which report by path first and by slug later.</summary>
internal sealed class IngestTracker(IReadOnlyList<string> sources, Action<IngestProgress> publish)
{
    private readonly Lock gate = new();
    private readonly List<Entry> entries = sources.Select(s => new Entry(s)).ToList();

    public void Convert(string source, ConversionReport? report) => Update(
        e => string.Equals(e.Source, source, StringComparison.Ordinal),
        e =>
        {
            e.Conversion = report;
            e.State = report is null ? IngestBookState.Converting : OnShelf(report) ? IngestBookState.Converted : IngestBookState.Finished;
        });

    public void Index(string slug, IndexReport? report) => Update(
        e => IsBook(e, slug),
        e =>
        {
            e.Index = report;
            e.State = report is null ? IngestBookState.Indexing : report.Error is null ? IngestBookState.Indexed : IngestBookState.Finished;
        });

    public void Summarise(string slug, IndexGenerationReport? report) => Update(
        e => IsBook(e, slug),
        e =>
        {
            e.Summary = report;
            e.State = report is null ? IngestBookState.Summarising : IngestBookState.Finished;
        });

    public IReadOnlyList<string> ConvertedSlugs()
    {
        lock (gate)
        {
            return entries.Where(e => e.Conversion is not null && OnShelf(e.Conversion)).Select(e => e.Conversion!.Slug!).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        }
    }

    public IngestReport ToReport(string? error = null)
    {
        lock (gate)
        {
            return new IngestReport(entries.Select(Describe).ToList(), error);
        }
    }

    private static bool OnShelf(ConversionReport report) => report.Outcome is ConversionOutcome.Converted or ConversionOutcome.Unchanged;

    private static bool IsBook(Entry entry, string slug) =>
        entry.Conversion is not null && OnShelf(entry.Conversion) && string.Equals(entry.Conversion.Slug, slug, StringComparison.OrdinalIgnoreCase);

    private static IngestBookReport Describe(Entry entry)
    {
        var file = Path.GetFileName(entry.Source);
        switch (entry.Conversion)
        {
            case null:
                return new IngestBookReport(file, IngestOutcome.Failed, null, "Not finished");
            case { Outcome: ConversionOutcome.Duplicate } duplicate:
                return new IngestBookReport(file, IngestOutcome.Duplicate, duplicate.Slug, duplicate.Note);
            case { Outcome: ConversionOutcome.NeedsMetadata }:
                return new IngestBookReport(file, IngestOutcome.NeedsMetadata, null, "The file has no title and no ISBN");
            case { Outcome: ConversionOutcome.Converted or ConversionOutcome.Unchanged } converted:
                if (entry.Index is null or { Error: not null })
                {
                    return new IngestBookReport(file, IngestOutcome.Failed, converted.Slug, entry.Index is null ? "Converted, but not indexed yet" : "Not indexed: " + entry.Index.Error);
                }

                // A file converted by an earlier run that stopped before the index is new to the shelf now.
                var outcome = converted.Outcome == ConversionOutcome.Converted || entry.Index.Embedded + entry.Index.Reused > 0 ? IngestOutcome.Added : IngestOutcome.Unchanged;
                var incomplete = entry.Summary is { } s && (s.Failed > 0 || s.Entry == EntrySource.Failed);
                return new IngestBookReport(file, outcome, converted.Slug, converted.Note, incomplete, converted.Warnings is { Count: > 0 } ? converted.Warnings : null);
            default:
                return new IngestBookReport(file, IngestOutcome.Failed, null, entry.Conversion.Error);
        }
    }

    private void Update(Func<Entry, bool> match, Action<Entry> change)
    {
        lock (gate)
        {
            foreach (var entry in entries.Where(match))
            {
                change(entry);
            }

            publish(new IngestProgress(entries
                .Select(e => new IngestBookProgress(Path.GetFileName(e.Source), e.State, e.State == IngestBookState.Finished ? Describe(e).Outcome : null))
                .ToList()));
        }
    }

    private sealed class Entry(string source)
    {
        public string Source { get; } = source;

        public IngestBookState State { get; set; } = IngestBookState.Waiting;

        public ConversionReport? Conversion { get; set; }

        public IndexReport? Index { get; set; }

        public IndexGenerationReport? Summary { get; set; }
    }
}
