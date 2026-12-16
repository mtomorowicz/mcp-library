using System.Diagnostics.Metrics;

namespace Library.Infrastructure.Telemetry;

/// <summary>One meter for the library; the host registers <see cref="MeterName"/> with OpenTelemetry.</summary>
public static class LibraryMetrics
{
    public const string MeterName = "Library";

    internal static readonly Meter Meter = new(MeterName);

    public static readonly Histogram<double> SearchDuration = Meter.CreateHistogram<double>(
        "library.search.duration", unit: "ms", description: "End-to-end search_library latency, by mode and rerank flag");

    public static readonly Histogram<double> RerankDuration = Meter.CreateHistogram<double>(
        "library.rerank.duration", unit: "ms", description: "Cross-encoder round trip, tagged with the document count");
}
