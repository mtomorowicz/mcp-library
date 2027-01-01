using System.Diagnostics;

namespace Library.Infrastructure.Tests.Conversion;

internal static class Growth
{
    /// <summary>
    /// Eight times the input may take eight times as long. Code that reads the rest of the text again for every part
    /// of it takes sixty-four times as long, which is what a book written to keep the converter busy relies on.
    /// A limit in seconds says less: it holds on the machine it was chosen on, and the runner that measures coverage
    /// is many times slower.
    /// </summary>
    /// <param name="size">Large enough that the smaller run takes milliseconds, so the two can be compared.</param>
    /// <param name="prepare">Builds the input of that size and returns what is timed.</param>
    public static void ShouldBeLinear(int size, Func<int, Action> prepare)
    {
        var small = Fastest(prepare(size), 3);
        var large = Fastest(prepare(size * 8), 2);

        large.ShouldBeLessThan(small * 32, $"{size}: {small.TotalMilliseconds:0.0} ms, {size * 8}: {large.TotalMilliseconds:0.0} ms");
    }

    // The fastest of a few: a pause of the machine makes a run slower, never faster, and the first run of the small
    // input is the one that compiles the code.
    private static TimeSpan Fastest(Action run, int times)
    {
        var fastest = TimeSpan.MaxValue;
        for (var i = 0; i < times; i++)
        {
            var watch = Stopwatch.StartNew();
            run();
            watch.Stop();
            fastest = watch.Elapsed < fastest ? watch.Elapsed : fastest;
        }

        return fastest;
    }
}
