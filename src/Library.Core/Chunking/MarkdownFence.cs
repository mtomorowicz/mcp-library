namespace Library.Core.Chunking;

/// <summary>
/// Follows fenced code blocks line by line, by the CommonMark rules: a block closes only on a fence of the same
/// character that is at least as long as the one that opened it and carries no info string. A longer fence can
/// therefore hold a shorter one, and a tilde fence can hold backticks.
/// </summary>
public struct MarkdownFence
{
    private char marker;
    private int length;

    public readonly bool IsOpen => length > 0;

    /// <summary>True when the line opens or closes a block; every other line inside a block is code.</summary>
    public bool Read(string line)
    {
        if (!TryParse(line, out var lineMarker, out var lineLength, out var hasInfo))
        {
            return false;
        }

        if (!IsOpen)
        {
            marker = lineMarker;
            length = lineLength;
            return true;
        }

        if (lineMarker != marker || lineLength < length || hasInfo)
        {
            return false;
        }

        length = 0;
        return true;
    }

    /// <summary>Whether the line could open a block: three or more backticks or tildes, indented at most three spaces.</summary>
    public static bool IsFenceLine(string line) => TryParse(line, out _, out _, out _);

    private static bool TryParse(string line, out char marker, out int length, out bool hasInfo)
    {
        marker = '\0';
        length = 0;
        hasInfo = false;
        var start = 0;
        while (start < line.Length && start < 4 && line[start] == ' ')
        {
            start++;
        }

        if (start > 3 || start >= line.Length || line[start] is not ('`' or '~'))
        {
            return false;
        }

        marker = line[start];
        var end = start;
        while (end < line.Length && line[end] == marker)
        {
            end++;
        }

        length = end - start;
        if (length < 3)
        {
            return false;
        }

        var rest = line.AsSpan(end);
        hasInfo = !rest.IsWhiteSpace();

        // "```code```" on one line is inline code, not a block.
        return marker != '`' || !rest.Contains('`');
    }
}
