using Library.Core.Abstractions;
using Library.Core.Chunking;
using Library.Core.Tokenization;
using Library.Infrastructure.Conversion;
using Library.Infrastructure.Conversion.Epub;
using Library.Infrastructure.Conversion.Pdf;
using Library.Infrastructure.Eval;
using Library.Infrastructure.Hardware;
using Library.Infrastructure.Indexing;
using Library.Infrastructure.Mdns;
using Library.Infrastructure.Models;
using Library.Infrastructure.Pipeline;
using Library.Infrastructure.Postgres;
using Library.Infrastructure.Search;
using Library.Infrastructure.Telemetry;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Http.Resilience;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Options;
using Npgsql;

namespace Library.Infrastructure.Configuration;

public static class ServiceCollectionExtensions
{
    public static IServiceCollection AddLibraryInfrastructure(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddLibraryOptions(configuration);
        services.AddSingleton<ITokenCounter, BgeM3TokenCounter>();
        services.AddLibraryPostgres();
        services.AddTeiClients();
        services.AddSummaries();
        services.AddLibraryConversion();
        services.AddIngestPipeline();
        return services;
    }

    /// <summary>Stops a host when the served model does not fit the schema: at start-up, or when an embedding server that was away at start-up answers.</summary>
    public static IServiceCollection AddEmbeddingModelCheck(this IServiceCollection services)
    {
        services.TryAddSingleton(TimeProvider.System);
        return services.AddHostedService<EmbeddingDimensionCheck>();
    }

    /// <summary>Only the ingest host has the <c>mdns</c> command; the other hosts never need the name.</summary>
    public static IServiceCollection AddLibraryMdns(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddOptions<MdnsOptions>()
            .Bind(configuration.GetSection(MdnsOptions.Section))
            .ValidateDataAnnotations()
            .ValidateOnStart();
        services.TryAddSingleton(TimeProvider.System);
        services.AddSingleton<MdnsResponder>();
        return services;
    }

    /// <summary>The services both web hosts depend on, under the names of the compose file.</summary>
    /// <param name="modelServerDown">What a model server that does not answer makes of the host: Degraded for one that still serves most of what it is for.</param>
    public static IHealthChecksBuilder AddLibraryHealthChecks(this IServiceCollection services, HealthStatus modelServerDown = HealthStatus.Unhealthy)
    {
        // Below the 5 seconds the container health check waits, so a server that hangs is reported and not just timed out.
        var timeout = TimeSpan.FromSeconds(4);
        return services.AddHealthChecks()
            .AddNpgSql(sp => sp.GetRequiredService<NpgsqlDataSource>(), name: "postgres", timeout: timeout)
            .AddUrlGroup(sp => new Uri(sp.GetRequiredService<IOptions<ModelsOptions>>().Value.EmbedUrl, "health"), name: "tei-embed", failureStatus: modelServerDown, timeout: timeout)
            .AddUrlGroup(sp => new Uri(sp.GetRequiredService<IOptions<ModelsOptions>>().Value.RerankUrl, "health"), name: "tei-rerank", failureStatus: modelServerDown, timeout: timeout);
    }

    public static IServiceCollection AddLibraryOptions(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddOptions<LibraryOptions>()
            .Bind(configuration.GetSection(LibraryOptions.Section))
            .ValidateDataAnnotations()
            .Validate(IsParseableConnectionString, "Library:ConnectionString is not a valid Npgsql connection string")
            .ValidateOnStart();

        services.AddOptions<ModelsOptions>()
            .Bind(configuration.GetSection(ModelsOptions.Section))
            .ValidateDataAnnotations()
            .ValidateOnStart();

        services.AddOptions<SearchOptions>()
            .Bind(configuration.GetSection(SearchOptions.Section))
            .ValidateDataAnnotations()
            .Validate(o => o.RerankLimit <= o.DenseLimit + o.LexicalLimit, "Search:RerankLimit cannot exceed the candidate pool")
            .Validate(o => o.HnswEfSearch >= o.DenseLimit, "Search:HnswEfSearch must be at least Search:DenseLimit")
            .Validate(o => o.WeakScore <= o.ConfidentScore, "Search:WeakScore cannot exceed Search:ConfidentScore")
            .Validate(
                o => string.IsNullOrWhiteSpace(o.ReaderUrl) || (Uri.TryCreate(o.ReaderUrl, UriKind.Absolute, out var url) && (url.Scheme == Uri.UriSchemeHttp || url.Scheme == Uri.UriSchemeHttps)),
                "Search:ReaderUrl (WEB_URL) must be an http or https address")
            .ValidateOnStart();

        services.AddOptions<ConversionOptions>()
            .Bind(configuration.GetSection(ConversionOptions.Section))
            .ValidateDataAnnotations()
            .ValidateOnStart();

        services.AddOptions<SummaryOptions>()
            .Bind(configuration.GetSection(SummaryOptions.Section))
            .ValidateDataAnnotations()
            .Validate(o => !o.IsConfigured || !string.IsNullOrWhiteSpace(o.Model), "Summaries:Model is required when Summaries:BaseUrl is set")
            .ValidateOnStart();

        services.AddOptions<WorkerOptions>()
            .Bind(configuration.GetSection(WorkerOptions.Section))
            .ValidateDataAnnotations()
            .Validate(o => o.StaleAfterSeconds > 2 * o.PollSeconds, "Worker:StaleAfterSeconds must be more than twice Worker:PollSeconds")
            .ValidateOnStart();

        services.AddOptions<ChunkingOptions>()
            .Bind(configuration.GetSection(ChunkingOptions.Section))
            .ValidateDataAnnotations()
            .Validate(o => o.MinTokens < o.TargetTokens && o.TargetTokens <= o.MaxTokens, "Chunking token bounds must satisfy Min < Target <= Max")
            .ValidateOnStart();

        return services;
    }

    private static bool IsParseableConnectionString(LibraryOptions options)
    {
        try
        {
            _ = new NpgsqlConnectionStringBuilder(options.ConnectionString);
            return true;
        }
        catch (ArgumentException)
        {
            return false;
        }
    }

    private static IServiceCollection AddLibraryPostgres(this IServiceCollection services)
    {
        services.AddSingleton(sp =>
        {
            var options = sp.GetRequiredService<IOptions<LibraryOptions>>().Value;
            var builder = new NpgsqlDataSourceBuilder(options.ConnectionString);
            builder.UseVector();
            builder.UseLoggerFactory(sp.GetRequiredService<Microsoft.Extensions.Logging.ILoggerFactory>());
            return builder.Build();
        });
        services.AddSingleton<MigrationRunner>();
        services.AddSingleton<ILibraryStore, PostgresLibraryStore>();
        services.AddSingleton<IUsageLog, PostgresUsageLog>();
        services.AddSingleton<IIngestJobs, PostgresIngestJobs>();
        services.AddSingleton<PipelineLock>();
        services.AddSingleton<IChunker>(sp => new HeadingChunker(sp.GetRequiredService<IOptions<ChunkingOptions>>().Value, sp.GetRequiredService<ITokenCounter>()));
        services.AddSingleton<BatchEmbedder>();
        services.AddSingleton<BookIndexer>();
        services.AddSingleton<ISearchBackend, PostgresSearchBackend>();
        services.AddSingleton<SearchService>();
        services.AddSingleton<SectionReader>();
        services.AddSingleton<RelatedPassages>();
        services.TryAddSingleton(TimeProvider.System);
        services.AddSingleton<EvalRunner>();
        services.AddSingleton<IndexStatistics>();
        DapperTypeHandlers.Register();
        return services;
    }

    public static IServiceCollection AddLibraryConversion(this IServiceCollection services)
    {
        services.AddSingleton<ProcessRunner>();
        services.AddSingleton<PdfText>();
        services.AddSingleton<IHardwareProbe>(sp => new HardwareProbe(
            new NvidiaSmi(sp.GetRequiredService<ProcessRunner>(), sp.GetRequiredService<ILogger<NvidiaSmi>>()), new ProcFs(), sp.GetRequiredService<TimeProvider>()));
        services.AddSingleton<IConverter, EpubConverter>();
        services.AddSingleton<IConverter, MarkerConverter>();
        services.AddSingleton<LibraryConverter>();
        services.AddSingleton<PdfResplitter>();
        return services;
    }

    private static IServiceCollection AddTeiClients(this IServiceCollection services)
    {
        services.AddHttpClient<IEmbeddingClient, TeiEmbeddingClient>((sp, client) =>
            {
                var options = sp.GetRequiredService<IOptions<ModelsOptions>>().Value;
                client.BaseAddress = options.EmbedUrl;
                client.Timeout = Timeout.InfiniteTimeSpan;
            })
            .AddStandardResilienceHandler()
            .Configure(ModelServerTimeouts);

        services.AddHttpClient<IRerankClient, TeiRerankClient>((sp, client) =>
            {
                var options = sp.GetRequiredService<IOptions<ModelsOptions>>().Value;
                client.BaseAddress = options.RerankUrl;
                client.Timeout = Timeout.InfiniteTimeSpan;
            })
            .AddStandardResilienceHandler()
            .Configure(ModelServerTimeouts);
        return services;
    }

    /// <summary>
    /// The resilience handler's timeouts are the ones that count: it gives up an attempt and the whole request long
    /// before a timeout on the HttpClient could, so that one is switched off and these come from the options.
    /// </summary>
    private static void ModelServerTimeouts(HttpStandardResilienceOptions resilience, IServiceProvider services)
    {
        var options = services.GetRequiredService<IOptions<ModelsOptions>>().Value;
        var attempt = TimeSpan.FromSeconds(options.AttemptTimeoutSeconds);
        resilience.AttemptTimeout.Timeout = attempt;
        resilience.TotalRequestTimeout.Timeout = TimeSpan.FromSeconds(Math.Max(options.TotalTimeoutSeconds, options.AttemptTimeoutSeconds));

        // The handler refuses a sampling window shorter than two attempts.
        resilience.CircuitBreaker.SamplingDuration = TimeSpan.FromSeconds(Math.Max(30, 2 * options.AttemptTimeoutSeconds));
    }

    private static IServiceCollection AddSummaries(this IServiceCollection services)
    {
        // No retries: a local model can take a minute per chapter, and generate-index itself resumes from the cache.
        services.AddHttpClient<IChatCompletionClient, OpenAiChatCompletionClient>((sp, client) =>
            {
                var options = sp.GetRequiredService<IOptions<SummaryOptions>>().Value;
                var root = options.BaseUrl?.ToString() ?? "http://summaries.unconfigured/";
                client.BaseAddress = new Uri(root.EndsWith('/') ? root : root + "/");
                client.Timeout = TimeSpan.FromMinutes(5);
                if (!string.IsNullOrEmpty(options.ApiKey))
                {
                    client.DefaultRequestHeaders.Authorization = new("Bearer", options.ApiKey);
                }
            })
            .AddTypedClient<IChatCompletionClient>((http, sp) =>
            {
                var options = sp.GetRequiredService<IOptions<SummaryOptions>>().Value;
                return new OpenAiChatCompletionClient(http, options.Model, options.MaxOutputTokens);
            });
        services.AddSingleton(sp => TagVocabulary.Load(sp.GetRequiredService<IOptions<SummaryOptions>>().Value.TagsFile));
        services.AddSingleton<BookSummaryEmbedder>();
        services.AddSingleton<IndexGenerator>();
        return services;
    }

    private static IServiceCollection AddIngestPipeline(this IServiceCollection services)
    {
        services.AddSingleton<IngestPipeline>();
        services.AddSingleton<BookRemover>();
        services.AddSingleton<IngestWorker>();
        return services;
    }
}
