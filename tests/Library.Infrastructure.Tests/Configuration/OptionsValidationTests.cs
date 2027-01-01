using Library.Core.Chunking;
using Library.Infrastructure.Configuration;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace Library.Infrastructure.Tests.Configuration;

public sealed class OptionsValidationTests
{
    private static ServiceProvider Build(params (string Key, string Value)[] settings)
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(settings.ToDictionary(s => s.Key, s => (string?)s.Value))
            .Build();
        var services = new ServiceCollection();
        services.AddLibraryOptions(configuration);
        return services.BuildServiceProvider();
    }

    [Theory]
    [InlineData(null, null, 10, 30, 30)]
    [InlineData("60", "300", 60, 300, 120)]
    [InlineData("45", "20", 45, 45, 90)]
    public void Model_server_timeouts_come_from_the_options_and_reach_the_resilience_handler(string? attempt, string? total, int attemptSeconds, int totalSeconds, int samplingSeconds)
    {
        var settings = new Dictionary<string, string?> { ["Library:ConnectionString"] = "Host=localhost;Database=x;Username=x;Password=x" };
        if (attempt is not null)
        {
            settings["Models:AttemptTimeoutSeconds"] = attempt;
            settings["Models:TotalTimeoutSeconds"] = total;
        }

        var services = new ServiceCollection();
        services.AddLogging();
        services.AddLibraryInfrastructure(new ConfigurationBuilder().AddInMemoryCollection(settings).Build());
        using var provider = services.BuildServiceProvider();
        var monitor = provider.GetRequiredService<IOptionsMonitor<Microsoft.Extensions.Http.Resilience.HttpStandardResilienceOptions>>();

        foreach (var client in new[] { "IEmbeddingClient-standard", "IRerankClient-standard" })
        {
            var resilience = monitor.Get(client);
            resilience.AttemptTimeout.Timeout.ShouldBe(TimeSpan.FromSeconds(attemptSeconds));
            resilience.TotalRequestTimeout.Timeout.ShouldBe(TimeSpan.FromSeconds(totalSeconds));
            resilience.CircuitBreaker.SamplingDuration.ShouldBe(TimeSpan.FromSeconds(samplingSeconds));
        }

        // Resolving the clients builds the pipelines, which is where the handler validates its own options.
        provider.GetRequiredService<Library.Core.Abstractions.IEmbeddingClient>().ShouldNotBeNull();
        provider.GetRequiredService<Library.Core.Abstractions.IRerankClient>().ShouldNotBeNull();
    }

    [Theory]
    [InlineData("Models:AttemptTimeoutSeconds", "0")]
    [InlineData("Models:TotalTimeoutSeconds", "0")]
    public void A_timeout_of_zero_is_refused(string key, string value)
    {
        using var provider = Build(("Library:ConnectionString", "Host=localhost;Database=x;Username=x;Password=x"), (key, value));

        Should.Throw<OptionsValidationException>(() => provider.GetRequiredService<IOptions<ModelsOptions>>().Value);
    }

    [Fact]
    public void Missing_connection_string_fails_validation()
    {
        using var provider = Build(("Library:DataRoot", "/data/library"));

        var ex = Should.Throw<OptionsValidationException>(() => provider.GetRequiredService<IOptions<LibraryOptions>>().Value);
        ex.Message.ShouldContain("ConnectionString");
    }

    [Fact]
    public void Malformed_connection_string_fails_validation()
    {
        using var provider = Build(("Library:ConnectionString", "this is not = valid ; ;; ="));

        Should.Throw<OptionsValidationException>(() => provider.GetRequiredService<IOptions<LibraryOptions>>().Value);
    }

    [Fact]
    public void Valid_connection_string_binds()
    {
        using var provider = Build(("Library:ConnectionString", "Host=localhost;Database=library;Username=library;Password=x"));

        var options = provider.GetRequiredService<IOptions<LibraryOptions>>().Value;
        options.DataRoot.ShouldBe("/data/library");
    }

    [Fact]
    public void Defaults_match_the_design_plan()
    {
        using var provider = Build();

        var models = provider.GetRequiredService<IOptions<ModelsOptions>>().Value;
        models.EmbedModel.ShouldBe("BAAI/bge-m3");
        models.EmbedDimensions.ShouldBe(1024);

        var search = provider.GetRequiredService<IOptions<SearchOptions>>().Value;
        (search.DenseLimit, search.LexicalLimit, search.RerankLimit, search.RrfK).ShouldBe((50, 50, 20, 60));

        var chunking = provider.GetRequiredService<IOptions<ChunkingOptions>>().Value;
        (chunking.TargetTokens, chunking.MaxTokens, chunking.MinTokens, chunking.OverlapPercent).ShouldBe((600, 1000, 120, 15));
    }

    [Theory]
    [InlineData("Search:WeakScore", "0.8", "WeakScore")]
    [InlineData("Search:ReaderUrl", "shelf:8322", "ReaderUrl")]
    [InlineData("Search:ReaderUrl", "ftp://shelf/books", "ReaderUrl")]
    [InlineData("Search:ReaderUrl", "http://reader:secret@shelf:8322", "ReaderUrl")]
    [InlineData("Search:ReaderUrl", "http://shelf:8322/?tab=search", "ReaderUrl")]
    [InlineData("Search:ReaderUrl", "http://shelf:8322/#top", "ReaderUrl")]
    public void Search_settings_that_cannot_work_fail_validation(string key, string value, string named)
    {
        using var provider = Build((key, value));

        Should.Throw<OptionsValidationException>(() => provider.GetRequiredService<IOptions<SearchOptions>>().Value).Message.ShouldContain(named);
    }

    [Theory]
    [InlineData("")]
    [InlineData("http://shelf:8322")]
    [InlineData("https://shelf.example/library/")]
    public void A_reader_address_is_optional_and_may_have_a_path(string value)
    {
        using var provider = Build(("Search:ReaderUrl", value), ("Search:WeakScore", "0.75"));

        provider.GetRequiredService<IOptions<SearchOptions>>().Value.ReaderUrl.ShouldBe(value);
    }

    [Fact]
    public void Inverted_chunking_bounds_fail_validation()
    {
        using var provider = Build(("Chunking:TargetTokens", "1200"), ("Chunking:MaxTokens", "1000"));

        Should.Throw<OptionsValidationException>(() => provider.GetRequiredService<IOptions<ChunkingOptions>>().Value);
    }

    [Fact]
    public void Environment_alias_feeds_configuration_with_lowest_precedence()
    {
        const string variable = "MCP_LIBRARY_TEST_PG";
        Environment.SetEnvironmentVariable(variable, "Host=from-env");
        try
        {
            var fromEnv = new ConfigurationBuilder()
                .AddEnvironmentAliases((variable, "Library:ConnectionString"))
                .Build();
            fromEnv["Library:ConnectionString"].ShouldBe("Host=from-env");

            var overridden = new ConfigurationBuilder()
                .AddInMemoryCollection(new Dictionary<string, string?> { ["Library:ConnectionString"] = "Host=explicit" })
                .AddEnvironmentAliases((variable, "Library:ConnectionString"))
                .Build();
            overridden["Library:ConnectionString"].ShouldBe("Host=explicit");
        }
        finally
        {
            Environment.SetEnvironmentVariable(variable, null);
        }
    }
}
