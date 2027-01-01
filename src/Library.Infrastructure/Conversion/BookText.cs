namespace Library.Infrastructure.Conversion;

internal static class BookText
{
    // For every pattern that reads the text of a book: a page written to make one of them search for hours ends the
    // conversion of that book with an error instead of holding the queue. Ordinary matches take microseconds.
    public const int MatchTimeout = 10_000;
}
