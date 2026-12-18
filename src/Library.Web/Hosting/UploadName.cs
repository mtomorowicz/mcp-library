using System.Text;
using Library.Core.Model;

namespace Library.Web.Hosting;

/// <summary>Turns the name a browser sends into a plain file name that Linux and Windows both accept.</summary>
internal static class UploadName
{
    /// <summary>File systems allow 255 bytes; the rest is room for the number that <c>raw/.removed/</c> may append.</summary>
    private const int MaxBytes = 240;

    private static readonly HashSet<string> Devices = new(
        ["CON", "PRN", "AUX", "NUL", .. Enumerable.Range(0, 10).SelectMany(n => new[] { $"COM{n}", $"LPT{n}" })], StringComparer.OrdinalIgnoreCase);

    /// <param name="format">What the content turned out to be; the tools that convert it go by the extension.</param>
    public static string Clean(string? given, BookFormat format)
    {
        var name = (given ?? "").Split('/', '\\')[^1];
        name = string.Concat(name.Where(c => !char.IsControl(c) && !"<>:\"|?*".Contains(c, StringComparison.Ordinal))).Trim().TrimStart('.').TrimEnd('.', ' ');
        var extension = format == BookFormat.Epub ? ".epub" : ".pdf";
        var stem = name.EndsWith(extension, StringComparison.OrdinalIgnoreCase) ? name[..^extension.Length].TrimEnd('.', ' ') : name;
        if (stem.Length == 0)
        {
            stem = "book";
        }
        else if (Devices.Contains(stem.Split('.')[0]))
        {
            stem = "_" + stem;
        }

        var cut = new StringBuilder();
        var bytes = extension.Length;
        foreach (var rune in stem.EnumerateRunes())
        {
            bytes += rune.Utf8SequenceLength;
            if (bytes > MaxBytes)
            {
                break;
            }

            cut.Append(rune);
        }

        return cut.ToString().TrimEnd('.', ' ') + extension;
    }
}
