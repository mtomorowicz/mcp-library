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
}
