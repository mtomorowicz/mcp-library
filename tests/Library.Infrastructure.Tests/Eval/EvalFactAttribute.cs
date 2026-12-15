namespace Library.Infrastructure.Tests.Eval;

/// <summary>Runs only against a live stack: needs the connection string, the TEI URLs and an evaluation set under the data root.</summary>
[AttributeUsage(AttributeTargets.Method)]
public sealed class EvalFactAttribute : FactAttribute
{
    public EvalFactAttribute()
    {
        var missing = new[] { "PG_CONNECTION", "Library__DataRoot", "Models__EmbedUrl", "Models__RerankUrl" }
            .Where(v => string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(v)))
            .ToList();
        if (missing.Count > 0)
        {
            Skip = "Eval needs environment variables: " + string.Join(", ", missing);
            return;
        }

        var queries = RetrievalQualityTests.QueriesPath();
        if (!File.Exists(queries))
        {
            Skip = $"Eval needs an evaluation set at {queries}";
        }
    }
}
