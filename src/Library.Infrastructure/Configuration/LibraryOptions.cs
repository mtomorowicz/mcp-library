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

    /// <summary>Seconds one request to a model server may take before it is given up and tried again. A server without a GPU needs more.</summary>
    [Range(1, 600)]
    public int AttemptTimeoutSeconds { get; init; } = 10;

    /// <summary>Seconds a request may take with all its retries; a search falls back, and an indexing run stops, after this long.</summary>
    [Range(1, 3600)]
    public int TotalTimeoutSeconds { get; init; } = 30;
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

    /// <summary>Weight of the lexical list in the fusion, the dense list weighing 1. Zero makes hybrid search dense-only.</summary>
    [Range(0.0, 1.0)]
    public double LexicalWeight { get; init; } = 1.0;

    /// <summary>Set per query with <c>SET LOCAL</c>; must be at least the dense limit or HNSW returns fewer rows.</summary>
    [Range(10, 1000)]
    public int HnswEfSearch { get; init; } = 100;

    /// <summary>Search hits carry an excerpt of this many characters; <c>read_section</c> is the way to get full text.</summary>
    [Range(100, 10000)]
    public int ExcerptChars { get; init; } = 1200;

    /// <summary>At most this many hits from one book in a result; the rest of topK comes from the next-best books. Zero disables the cap; a search restricted to a single book is never capped.</summary>
    [Range(0, 20)]
    public int MaxHitsPerBook { get; init; } = 3;

    /// <summary>
    /// A best rerank score from here on is confidence "high", one below <see cref="WeakScore"/> "low". Measured with
    /// bge-reranker-v2-m3: 95 % of the questions the shelf answers score 0.78 or more, and questions it cannot
    /// answer stay below 0.3. Another reranker needs its own numbers.
    /// </summary>
    [Range(0.0, 1.0)]
    public double ConfidentScore { get; init; } = 0.75;

    [Range(0.0, 1.0)]
    public double WeakScore { get; init; } = 0.3;

    /// <summary>Where people reach the web UI, e.g. <c>http://server:8322</c>; normally <c>WEB_URL</c>. Hits link to the reader there; unset, they carry no link.</summary>
    public string? ReaderUrl { get; init; }
}

/// <summary>Chapter summaries for the generated index. Unset <see cref="BaseUrl"/> means <c>generate-index</c> is unavailable.</summary>
public sealed record SummaryOptions
{
    public const string Section = "Summaries";

    /// <summary>OpenAI-compatible root, e.g. <c>http://litellm:4000/v1/</c>; normally supplied through <c>LITELLM_URL</c>.</summary>
    public Uri? BaseUrl { get; init; }

    /// <summary>Model name as the endpoint knows it; normally <c>LITELLM_MODEL</c>.</summary>
    public string Model { get; init; } = "";

    /// <summary>Sent as a Bearer token when set; normally <c>LITELLM_API_KEY</c>.</summary>
    public string? ApiKey { get; init; }

    /// <summary>Chapter text handed to the model is cut here (bge-m3 tokens); headings are always sent in full.</summary>
    [Range(1000, 200000)]
    public int MaxInputTokens { get; init; } = 12000;

    /// <summary>Completion cap. Reasoning models spend most of it thinking before the one-line answer, so keep it well above the answer length.</summary>
    [Range(100, 32000)]
    public int MaxOutputTokens { get; init; } = 2048;

    [Range(1, 16)]
    public int Concurrency { get; init; } = 2;

    [Range(10, 100)]
    public int MaxWords { get; init; } = 35;

    /// <summary>Tag vocabulary for book entries; a relative path is resolved against the application directory.</summary>
    [Required]
    public string TagsFile { get; init; } = "config/tags.json";

    public bool IsConfigured => BaseUrl is not null;
}
