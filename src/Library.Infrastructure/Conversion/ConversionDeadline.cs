using System.Diagnostics;

namespace Library.Infrastructure.Conversion;

// The time one book may take. The limit on a single pattern bounds one match, and a page can be written so that a
// quick match is made a million times; checked between the pages, this bounds the book.
internal sealed class ConversionDeadline(TimeSpan limit)
{
    private readonly long started = Stopwatch.GetTimestamp();

    public void Check()
    {
        if (Stopwatch.GetElapsedTime(started) > limit)
        {
            throw new InvalidDataException($"The book took longer than {limit.TotalMinutes:0} minutes to convert and was given up");
        }
    }
}
