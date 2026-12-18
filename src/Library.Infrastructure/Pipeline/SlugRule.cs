using Library.Infrastructure.Conversion;
using Library.Infrastructure.Conversion.Epub;

namespace Library.Infrastructure.Pipeline;

/// <summary>The converter replaces the folder of a slug it is given, so a slug typed by a person is checked before it gets there.</summary>
public static class SlugRule
{
    /// <param name="file">Name in <c>raw/</c> of the book that is to get the slug.</param>
    /// <returns>Why the slug cannot be used, or null.</returns>
    public static async Task<string?> CheckAsync(string dataRoot, string file, string slug, CancellationToken cancellationToken)
    {
        if (!Slugger.IsSlug(slug))
        {
            return $"'{slug}' is not a slug: use lower-case letters, digits and single dashes";
        }

        var holder = BookManifestFile.TryRead(Path.Combine(dataRoot, "md", slug, BookManifestFile.FileName));
        if (holder is null)
        {
            return null;
        }

        var source = Path.Combine(dataRoot, "raw", file);
        return File.Exists(source) && holder.Book.SourceSha256 == await EpubConverter.HashAsync(source, cancellationToken).ConfigureAwait(false)
            ? null
            : $"The slug '{slug}' belongs to '{holder.Book.Title}'";
    }
}
