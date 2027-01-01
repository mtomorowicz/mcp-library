using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Library.Core.Chunking;

namespace Library.Infrastructure.Conversion.Epub;

/// <summary>
/// Puts the pictures of a book into its <c>assets</c> folder, named by their content. pandoc used to do this with
/// <c>--extract-media</c>, which made it read whatever a page pointed at; it now runs with <c>--sandbox</c> and
/// reads nothing but the page, so the pictures are copied here and the page is given their new names.
/// </summary>
internal sealed partial class BookPictures(string bookDirectory)
{
    public const string Folder = "assets";

    // What the web reader serves as a picture; anything else in a src is not one.
    private static readonly Dictionary<string, string> Extensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ["image/png"] = ".png", ["image/jpeg"] = ".jpg", ["image/jpg"] = ".jpg", ["image/gif"] = ".gif",
        ["image/svg+xml"] = ".svg", ["image/webp"] = ".webp", ["image/bmp"] = ".bmp",
    };

    /// <returns>The link to a copy of the file, or null when its name does not say it is a picture.</returns>
    public string? Copy(string file)
    {
        var extension = Path.GetExtension(file).ToLowerInvariant();
        if (extension == ".jpeg")
        {
            extension = ".jpg";
        }

        return Extensions.ContainsValue(extension) ? Write(File.ReadAllBytes(file), extension) : null;
    }

    /// <summary>
    /// Leaves in the text only pictures that are files of the book. One that pandoc wrote as a <c>data:</c> address
    /// (the page carried it that way, or it is an inline SVG drawing) becomes a file. Any other, with an empty
    /// source or one the page rewriting did not reach, gives way to its description.
    /// </summary>
    public string Settle(string markdown)
    {
        if (!markdown.Contains("![", StringComparison.Ordinal))
        {
            return markdown;
        }

        var lines = markdown.Split('\n');
        var fence = default(MarkdownFence);
        for (var i = 0; i < lines.Length; i++)
        {
            if (!fence.Read(lines[i]) && !fence.IsOpen)
            {
                lines[i] = Picture().Replace(lines[i], m => Link(m.Groups["target"].Value) is { } link ? $"![{m.Groups["alt"].Value}]({link})" : m.Groups["alt"].Value);
            }
        }

        return string.Join('\n', lines);
    }

    private string? Link(string target)
    {
        if (target.StartsWith(Folder + "/", StringComparison.Ordinal))
        {
            return target;
        }

        var data = DataAddress().Match(target);
        if (!data.Success || !Extensions.TryGetValue(data.Groups["type"].Value, out var extension))
        {
            return null;
        }

        try
        {
            var text = Uri.UnescapeDataString(data.Groups["data"].Value);
            var bytes = data.Groups["parameters"].Value.EndsWith(";base64", StringComparison.OrdinalIgnoreCase) ? Convert.FromBase64String(text) : Encoding.UTF8.GetBytes(text);
            return bytes.Length == 0 ? null : Write(bytes, extension);
        }
        catch (FormatException)
        {
            return null;
        }
    }

    private string Write(byte[] bytes, string extension)
    {
        var name = Convert.ToHexStringLower(SHA256.HashData(bytes).AsSpan(0, 20)) + extension;
        var folder = Path.Combine(bookDirectory, Folder);
        Directory.CreateDirectory(folder);
        var path = Path.Combine(folder, name);
        if (!File.Exists(path))
        {
            File.WriteAllBytes(path, bytes);
        }

        return $"{Folder}/{name}";
    }

    // The title is read up to the quote that closes the link: pandoc writes a quote inside a title as it is.
    [GeneratedRegex(@"!\[(?<alt>(?:\\.|[^\]\\])*)\]\((?<target>[^)\s]*)(?:\s+"".*?"")?\)")]
    private static partial Regex Picture();

    [GeneratedRegex(@"^data:(?<type>[^;,]+)(?<parameters>(?:;[^;,]+)*),(?<data>.*)$", RegexOptions.IgnoreCase | RegexOptions.Singleline)]
    private static partial Regex DataAddress();
}
