using System.Diagnostics.Metrics;
using Library.Core.Abstractions;

namespace Library.Infrastructure.Telemetry;

/// <summary>Latest per-book index counts, published as observable gauges; a host refreshes the snapshot on a timer.</summary>
public sealed class IndexStatistics
{
    private IReadOnlyList<BookIndexStatus> snapshot = [];

    public IndexStatistics()
    {
        LibraryMetrics.Meter.CreateObservableGauge("library.chunks", ObserveChunks, unit: "{chunk}", description: "Stored chunks per book");
        LibraryMetrics.Meter.CreateObservableGauge("library.books", () => (long)snapshot.Count(b => b.IndexedAt is not null), unit: "{book}", description: "Books with a completed index");
    }

    public DateTimeOffset? RefreshedAt { get; private set; }

    public void Update(IReadOnlyList<BookIndexStatus> status)
    {
        snapshot = status;
        RefreshedAt = DateTimeOffset.UtcNow;
    }

    private IEnumerable<Measurement<long>> ObserveChunks() =>
        snapshot.Select(b => new Measurement<long>(b.Chunks, new KeyValuePair<string, object?>("book", b.Slug)));
}
