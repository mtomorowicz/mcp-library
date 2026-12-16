using System.Text.Json;
using System.Text.Json.Serialization;

namespace Library.Infrastructure.Indexing;

/// <param name="About">What the tag covers; shown to the summary model so it picks consistently.</param>
/// <param name="Group">The heading the tag sits under when the shelf is described ("AI", "Software"); tags without one go under "Other".</param>
public sealed record TagDefinition(string Tag, string About, string? Group = null)
{
    public const string DefaultGroup = "Other";

    public string GroupLabel => string.IsNullOrWhiteSpace(Group) ? DefaultGroup : Group.Trim();
}

/// <summary>The closed set of subject tags a book may carry; loaded from <c>Summaries:TagsFile</c>.</summary>
public sealed class TagVocabulary
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { ReadCommentHandling = JsonCommentHandling.Skip };

    private readonly Dictionary<string, TagDefinition> byTag;

    public TagVocabulary(IReadOnlyList<TagDefinition> tags)
    {
        if (tags.Count == 0)
        {
            throw new FormatException("The tag vocabulary is empty");
        }

        byTag = new Dictionary<string, TagDefinition>(StringComparer.OrdinalIgnoreCase);
        foreach (var tag in tags)
        {
            if (string.IsNullOrWhiteSpace(tag.Tag) || string.IsNullOrWhiteSpace(tag.About))
            {
                throw new FormatException("Every tag needs a tag and an about");
            }

            if (!byTag.TryAdd(tag.Tag.Trim().ToLowerInvariant(), tag))
            {
                throw new FormatException($"Duplicate tag '{tag.Tag}'");
            }
        }

        Tags = byTag.Values.ToList();
    }

    public IReadOnlyList<TagDefinition> Tags { get; }

    /// <summary>The group a tag belongs to, in the file's order of first appearance; unknown tags fall into the default group.</summary>
    public string GroupOf(string tag) =>
        byTag.TryGetValue(tag.Trim().ToLowerInvariant(), out var definition) ? definition.GroupLabel : TagDefinition.DefaultGroup;

    public IReadOnlyList<string> Groups => Tags.Select(t => t.GroupLabel).Distinct(StringComparer.Ordinal).ToList();

    public static TagVocabulary Load(string path)
    {
        var resolved = Path.IsPathRooted(path) ? path : Path.Combine(AppContext.BaseDirectory, path);
        if (!File.Exists(resolved))
        {
            throw new FileNotFoundException($"Tag vocabulary not found at {resolved}; set Summaries:TagsFile", resolved);
        }

        var tags = JsonSerializer.Deserialize<List<TagDefinition>>(File.ReadAllText(resolved), Json)
            ?? throw new FormatException($"{resolved} holds no tag list");
        return new TagVocabulary(tags);
    }

    /// <summary>Keeps the known tags in the order given, lower-cased and without repeats; anything else is dropped.</summary>
    public IReadOnlyList<string> Normalise(IEnumerable<string> candidates) =>
        candidates
            .Select(c => c.Trim().ToLowerInvariant())
            .Where(byTag.ContainsKey)
            .Distinct(StringComparer.Ordinal)
            .ToList();
}

internal sealed record BookEntryReply(
    [property: JsonPropertyName("summary")] string? Summary,
    [property: JsonPropertyName("tags")] IReadOnlyList<string>? Tags);
