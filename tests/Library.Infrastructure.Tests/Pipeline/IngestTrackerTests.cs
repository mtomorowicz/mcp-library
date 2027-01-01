using Library.Core.Model;
using Library.Infrastructure.Conversion;
using Library.Infrastructure.Indexing;
using Library.Infrastructure.Pipeline;

namespace Library.Infrastructure.Tests.Pipeline;

public sealed class IngestTrackerTests
{
    [Theory]
    [InlineData(5, 0, IngestOutcome.Added)]
    [InlineData(0, 5, IngestOutcome.Added)]
    [InlineData(0, 0, IngestOutcome.Unchanged)]
    public void A_file_converted_earlier_is_new_to_the_shelf_when_its_index_run_stored_passages(int embedded, int reused, IngestOutcome expected)
    {
        var tracker = new IngestTracker(["/raw/book.epub"], _ => { });
        tracker.Convert("/raw/book.epub", new ConversionReport("/raw/book.epub", ConversionOutcome.Unchanged, "book", 3, null));
        tracker.Index("book", new IndexReport("book", 3, 5, embedded, 5 - embedded - reused, 0, TimeSpan.Zero, Reused: reused));

        tracker.ToReport().Books.Single().Outcome.ShouldBe(expected);
    }
}
