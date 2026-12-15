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
