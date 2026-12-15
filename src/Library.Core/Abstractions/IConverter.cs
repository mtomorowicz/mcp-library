using Library.Core.Model;

namespace Library.Core.Abstractions;

public interface IConverter
{
    BookFormat Format { get; }

    /// <summary>Converts one raw book into <c>&lt;markdownRoot&gt;/&lt;slug&gt;/</c>: chapter files, assets and <c>book.json</c>.</summary>
    Task<ConversionResult> ConvertAsync(string sourcePath, string markdownRoot, CancellationToken cancellationToken);
}

public sealed record ConversionResult(BookManifest Manifest, string Directory);
