using System.Diagnostics.Metrics;
using Library.Core.Abstractions;
using Library.Infrastructure.Telemetry;

namespace Library.Infrastructure.Tests.Telemetry;

public sealed class IndexStatisticsTests
{
    [Fact]
    public void Publishes_chunks_per_book_and_the_indexed_book_count_from_the_latest_snapshot()
    {
        var statistics = new IndexStatistics();
        var chunks = new Dictionary<string, long>(StringComparer.Ordinal);
        long books = -1;
        using var listener = new MeterListener();
        listener.InstrumentPublished = (instrument, l) =>
        {
            if (instrument.Meter.Name == LibraryMetrics.MeterName && instrument.Name is "library.chunks" or "library.books")
            {
                l.EnableMeasurementEvents(instrument, statistics);
            }
        };
        listener.SetMeasurementEventCallback<long>((instrument, value, tags, state) =>
        {
            if (!ReferenceEquals(state, statistics))
            {
                return;
            }

            if (instrument.Name == "library.books")
            {
                books = value;
                return;
            }

            chunks[(string)tags.ToArray().Single(t => t.Key == "book").Value!] = value;
        });
        listener.Start();

        listener.RecordObservableInstruments();
        chunks.ShouldBeEmpty();
        books.ShouldBe(0);

        statistics.Update(
        [
            new BookIndexStatus("alice", 13, 12, 40, 0, "bge-m3", 2, DateTimeOffset.UtcNow),
            new BookIndexStatus("draft", 3, 2, 0, 2, null, null, null),
        ]);
        listener.RecordObservableInstruments();

        chunks.ShouldBe(new Dictionary<string, long> { ["alice"] = 40, ["draft"] = 0 });
        books.ShouldBe(1);
        statistics.RefreshedAt.ShouldNotBeNull();
    }
}
