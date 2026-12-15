using System.ComponentModel.DataAnnotations;

namespace Library.Infrastructure.Configuration;

public sealed record LibraryOptions
{
    public const string Section = "Library";

    [Required]
    public string DataRoot { get; init; } = "/data/library";

    /// <summary>Npgsql connection string; normally supplied through the <c>PG_CONNECTION</c> environment variable.</summary>
    [Required]
    public string ConnectionString { get; init; } = "";
}

public sealed record ModelsOptions
{
    public const string Section = "Models";

    [Required]
    public Uri EmbedUrl { get; init; } = new("http://tei-embed");

    [Required]
    public string EmbedModel { get; init; } = "BAAI/bge-m3";

    /// <summary>Asserted against the model at start-up; the schema column is <c>halfvec(1024)</c>.</summary>
    [Range(1, 4096)]
    public int EmbedDimensions { get; init; } = 1024;

    [Required]
    public Uri RerankUrl { get; init; } = new("http://tei-rerank");
}

public sealed record SearchOptions
{
    public const string Section = "Search";

    [Range(1, 500)]
    public int DenseLimit { get; init; } = 50;

    [Range(1, 500)]
    public int LexicalLimit { get; init; } = 50;

    [Range(1, 100)]
    public int RerankLimit { get; init; } = 20;

    [Range(1, 1000)]
    public int RrfK { get; init; } = 60;

    /// <summary>Set per query with <c>SET LOCAL</c>; must be at least the dense limit or HNSW returns fewer rows.</summary>
    [Range(10, 1000)]
    public int HnswEfSearch { get; init; } = 100;

    /// <summary>Search hits carry an excerpt of this many characters; <c>read_section</c> is the way to get full text.</summary>
    [Range(100, 10000)]
    public int ExcerptChars { get; init; } = 1200;
}
