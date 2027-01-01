using System.Diagnostics;

namespace Library.Infrastructure.Tests.Conversion;

internal static class Growth
{
    private const int Factor = 8;

    // Between eight times, which is what reading the text once costs, and sixty-four.
    private const int Limit = 32;

    private static readonly TimeSpan LongEnough = TimeSpan.FromMilliseconds(20);

    private static readonly TimeSpan Quick = TimeSpan.FromMilliseconds(50);

    /// <summary>
    /// Eight times the input may take eight times as long. Code that reads the rest of the text again for every part
    /// of it takes sixty-four times as long, which is what a book written to keep the converter busy relies on.
    /// A limit in seconds says less: it holds on the machine it was chosen on, and the runner that measures coverage
    /// is many times slower.
    /// </summary>
    /// <param name="size">The smallest input that is compared; a larger one is taken on a machine that reads this one too fast to time.</param>
    /// <param name="prepare">Builds the input of that size and returns what is timed.</param>
    public static void ShouldBeLinear(int size, Func<int, Action> prepare)
    {
        var small = prepare(size);
        small();
        for (var grown = 1; grown < Factor && Time(small) < LongEnough; grown *= 2)
        {
            size *= 2;
            small = prepare(size);
        }

        // A runner shared with the other test projects gives a run half a processor one moment and a whole one the
        // next. Two runs one after the other get much the same, so each pair is compared by itself, and one pair
        // that kept the proportion is enough: being interrupted makes code look slower, never faster.
        var large = prepare(size * Factor);
        var pairs = Enumerable.Range(0, 4).Select(_ => (Small: Time(small), Large: Time(large))).ToList();
        if (pairs.Min(pair => pair.Large) < Quick)
        {
            return;
        }

        pairs.Min(pair => pair.Large / pair.Small).ShouldBeLessThan(
            Limit,
            $"{size} against {size * Factor}: " + string.Join(", ", pairs.Select(pair => $"{pair.Small.TotalMilliseconds:0.0} and {pair.Large.TotalMilliseconds:0.0} ms")));
    }

    private static TimeSpan Time(Action run)
    {
        var watch = Stopwatch.StartNew();
        run();
        watch.Stop();
        return watch.Elapsed;
    }
}
