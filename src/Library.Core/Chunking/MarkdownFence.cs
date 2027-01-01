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
    private int column;
    private int quotes;

    public readonly bool IsOpen => length > 0;

    /// <summary>The fence that opens a block like the one that is open, without its info string; null outside a block.</summary>
    public readonly string? Opener => IsOpen ? new string(marker, length) : null;

    /// <summary>True when the line opens or closes a block; every other line inside a block is code.</summary>
    public bool Read(string line)
    {
        // A block opened in a quotation ends with the quotation, closed or not: without this a quoted block that
        // nothing closes took the rest of the chapter.
        if (IsOpen && quotes > 0 && !string.IsNullOrWhiteSpace(line) && Quotes(line) < quotes)
        {
            length = 0;
        }

        if (!TryParse(line, out var lineMarker, out var lineLength, out var hasInfo, out var at))
        {
            return false;
        }

        if (!IsOpen)
        {
            marker = lineMarker;
            length = lineLength;
            column = at.Column;
            quotes = at.Quotes;
            return true;
        }

        // The closing fence stands where the code stands: in the same quotation, behind no list marker, and no
        // deeper than three columns past the opening one. A fence the code itself shows (in a comment, a
        // docstring, a diff) is code.
        if (lineMarker != marker || lineLength < length || hasInfo || at.InItem || at.Quotes != quotes || at.Column > column + 3)
        {
            return false;
        }

        length = 0;
        return true;
    }

    /// <summary>Whether the line could open a block: three or more backticks or tildes, behind nothing but the indent and markers of a list or quotation.</summary>
    public static bool IsFenceLine(string line) => TryParse(line, out _, out _, out _, out _);

    private static bool TryParse(string line, out char marker, out int length, out bool hasInfo, out (int Column, int Quotes, bool InItem) at)
    {
        marker = '\0';
        length = 0;
        hasInfo = false;
        at = default;
        // A block inside a list or a quotation stands behind what that container writes in front of its lines: the
        // indent of the item ("    ```"), the marker itself when the block opens the item ("1. ```"), or "> ". Read
        // without them, the fence that closes such a block (indented by the width of the marker, often three) was
        // taken for one that opens a block, and the text behind it for code.
        var start = 0;
        while (start < line.Length)
        {
            if (line[start] is ' ' or '\t' or '>')
            {
                at.Quotes += line[start] == '>' ? 1 : 0;
                start++;
            }
            else if (ListMarker(line, start) is > 0 and var width)
            {
                at.InItem = true;
                start += width;
            }
            else
            {
                break;
            }
        }

        if (start >= line.Length || line[start] is not ('`' or '~'))
        {
            return false;
        }

        at.Column = start;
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

        // "```code```" on one line is inline code, not a block, and "~~~/old~~ is gone" is a struck-out text that
        // begins with a tilde: pandoc writes both, and neither converter writes a tilde in what follows a fence.
        return !rest.Contains(marker);
    }

    private static int Quotes(string line)
    {
        var count = 0;
        foreach (var c in line)
        {
            if (c == '>')
            {
                count++;
            }
            else if (c is not (' ' or '\t'))
            {
                break;
            }
        }

        return count;
    }

    /// <summary>The width of "- ", "* ", "+ ", "1. " or "1) " at this place, or 0.</summary>
    private static int ListMarker(string line, int at)
    {
        var end = at;
        if (line[end] is '-' or '*' or '+')
        {
            end++;
        }
        else
        {
            while (end < line.Length && end - at < 9 && char.IsAsciiDigit(line[end]))
            {
                end++;
            }

            if (end == at || end >= line.Length || line[end] is not ('.' or ')'))
            {
                return 0;
            }

            end++;
        }

        return end < line.Length && line[end] == ' ' ? end - at + 1 : 0;
    }
}
