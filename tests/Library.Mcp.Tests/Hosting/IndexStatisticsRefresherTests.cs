using System.Diagnostics.Metrics;
using Library.Infrastructure.Telemetry;
using Library.Mcp.Hosting;
using Microsoft.Extensions.DependencyInjection;

namespace Library.Mcp.Tests.Hosting;

[Collection(McpServerTests.Name)]
public sealed class IndexStatisticsRefresherTests(McpServerFixture server)
{
    [Fact]
    public async Task Refresh_reads_the_store_and_the_chunk_gauge_reports_both_fixture_books()
    {
        var statistics = server.Factory.Services.GetRequiredService<IndexStatistics>();
        var refresher = server.Factory.Services.GetRequiredService<IndexStatisticsRefresher>();
        var chunks = new Dictionary<string, long>(StringComparer.Ordinal);
        using var listener = new MeterListener();
        listener.InstrumentPublished = (instrument, l) =>
        {
            if (instrument.Meter.Name == LibraryMetrics.MeterName && instrument.Name == "library.chunks")
            {
                l.EnableMeasurementEvents(instrument, statistics);
            }
        };
        listener.SetMeasurementEventCallback<long>((_, value, tags, state) =>
        {
            if (ReferenceEquals(state, statistics))
            {
                chunks[(string)tags.ToArray().Single(t => t.Key == "book").Value!] = value;
            }
        });
        listener.Start();

        await refresher.RefreshAsync(CancellationToken.None);
        listener.RecordObservableInstruments();

        chunks.Keys.ShouldContain("alice-s-adventures-in-wonderland");
        chunks.Keys.ShouldContain("flatland");
        chunks["alice-s-adventures-in-wonderland"].ShouldBeGreaterThan(30);
        server.Factory.Services.GetServices<Microsoft.Extensions.Hosting.IHostedService>().ShouldContain(refresher);
    }
}
