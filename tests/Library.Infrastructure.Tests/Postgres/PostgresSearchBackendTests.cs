using Library.Core.Chunking;
using Library.Core.Model;
using Library.Core.Text;
using Library.Infrastructure.Configuration;
using Library.Infrastructure.Postgres;
using Library.Infrastructure.Tests.Indexing;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Npgsql;

namespace Library.Infrastructure.Tests.Postgres;

[Collection(SharedPostgres.Name)]
public sealed class PostgresSearchBackendTests(PostgresFixture postgres) : IAsyncLifetime
{
    private NpgsqlDataSource dataSource = null!;
    private PostgresLibraryStore store = null!;
    private PostgresSearchBackend backend = null!;
    private int alphaId;
    private int betaId;

    public async Task InitializeAsync()
    {
        DapperTypeHandlers.Register();
        var builder = new NpgsqlDataSourceBuilder(postgres.ConnectionString);
        builder.UseVector();
        dataSource = builder.Build();
        new MigrationRunner(Options.Create(new LibraryOptions { ConnectionString = postgres.ConnectionString }), NullLogger<MigrationRunner>.Instance).Run();
        store = new PostgresLibraryStore(dataSource);
        backend = new PostgresSearchBackend(dataSource, Options.Create(new SearchOptions { DenseLimit = 5, LexicalLimit = 5, HnswEfSearch = 40 }));

        alphaId = await Seed("search-alpha", "Alpha", ["The zebra crossing was painted overnight.", "Pelicans nest on the harbour wall.", "A quiet paragraph about nothing in particular."]);
        betaId = await Seed("search-beta", "Beta", ["Zebra stripes confuse predators.", "Harbour tides follow the moon.", "Another filler paragraph with ordinary words."]);
    }

    public async Task DisposeAsync() => await dataSource.DisposeAsync();

    [Fact]
    public async Task Dense_returns_the_chunk_whose_vector_matches_first_and_honours_the_book_filter()
    {
        var target = Embed("search-alpha", 1, 1, "Pelicans nest on the harbour wall.");

        var all = await backend.FindCandidatesAsync(target.Embedding, "ignored", null, SearchMode.Dense, CancellationToken.None);
        all.Dense[0].ShouldBe(target.Chunk.Id);
        all.Dense.Count.ShouldBe(5);
        all.Lexical.ShouldBeEmpty();

        var betaOnly = await backend.FindCandidatesAsync(target.Embedding, "ignored", [betaId], SearchMode.Dense, CancellationToken.None);
        betaOnly.Dense.Count.ShouldBe(3);
        var loaded = await backend.LoadChunksAsync(betaOnly.Dense, CancellationToken.None);
        loaded.ShouldAllBe(c => c.Book == "search-beta");
    }

    [Fact]
    public async Task Lexical_uses_websearch_syntax_ranks_heading_matches_and_honours_the_filter()
    {
        // The container is shared with the indexer tests, which load two public-domain books, so every count is scoped to the seeded books.
        int[] seeded = [alphaId, betaId];
        var hits = await backend.FindCandidatesAsync(ReadOnlyMemory<float>.Empty, "zebra", seeded, SearchMode.Lexical, CancellationToken.None);
        hits.Dense.ShouldBeEmpty();
        var loaded = await backend.LoadChunksAsync(hits.Lexical, CancellationToken.None);
        loaded.Count.ShouldBe(2);
        loaded.ShouldAllBe(c => c.Content.Contains("ebra", StringComparison.Ordinal));

        var alphaOnly = await backend.FindCandidatesAsync(ReadOnlyMemory<float>.Empty, "zebra OR harbour", [alphaId], SearchMode.Lexical, CancellationToken.None);
        var alphaChunks = await backend.LoadChunksAsync(alphaOnly.Lexical, CancellationToken.None);
        alphaChunks.Select(c => c.Ordinal).Order().ShouldBe([0, 1]);

        var negated = await backend.FindCandidatesAsync(ReadOnlyMemory<float>.Empty, "zebra -stripes", seeded, SearchMode.Lexical, CancellationToken.None);
        negated.Lexical.Count.ShouldBe(1);

        // Full matches first, then partial matches: "harbour wall" matches one chunk fully and two chunks on "harbour" alone.
        var partial = await backend.FindCandidatesAsync(ReadOnlyMemory<float>.Empty, "harbour wall", seeded, SearchMode.Lexical, CancellationToken.None);
        var partialChunks = await backend.LoadChunksAsync(partial.Lexical, CancellationToken.None);
        partialChunks.Count.ShouldBe(2);
        partialChunks[0].Content.ShouldContain("harbour wall");

        // Three or more terms: a partial match needs two of them. "zebra" or "harbour" alone no longer qualifies.
        var pairs = await backend.FindCandidatesAsync(ReadOnlyMemory<float>.Empty, "zebra harbour moon", seeded, SearchMode.Lexical, CancellationToken.None);
        (await backend.LoadChunksAsync(pairs.Lexical, CancellationToken.None)).Single().Content.ShouldContain("Harbour tides follow the moon");

        // Operators switch the fallback off: a quoted phrase plus an absent word is a precise query with no answer.
        var phrase = await backend.FindCandidatesAsync(ReadOnlyMemory<float>.Empty, "\"painted overnight\"", seeded, SearchMode.Lexical, CancellationToken.None);
        (await backend.LoadChunksAsync(phrase.Lexical, CancellationToken.None)).Single().Content.ShouldContain("painted overnight");
        (await backend.FindCandidatesAsync(ReadOnlyMemory<float>.Empty, "\"painted overnight\" nothing", seeded, SearchMode.Lexical, CancellationToken.None)).Lexical.ShouldBeEmpty();

        // A minus that excludes nothing: arithmetic keeps both words, and a lone "-stripes" asks for the word.
        var minus = await backend.FindCandidatesAsync(ReadOnlyMemory<float>.Empty, "zebra - stripes", seeded, SearchMode.Lexical, CancellationToken.None);
        (await backend.LoadChunksAsync(minus.Lexical, CancellationToken.None))[0].Content.ShouldContain("Zebra stripes");
        var flag = await backend.FindCandidatesAsync(ReadOnlyMemory<float>.Empty, "-stripes", seeded, SearchMode.Lexical, CancellationToken.None);
        (await backend.LoadChunksAsync(flag.Lexical, CancellationToken.None)).ShouldAllBe(c => c.Content.Contains("stripes", StringComparison.Ordinal));
        flag.Lexical.ShouldNotBeEmpty();

        // Operators and single letters are not words: nothing to look up, and no error. A pasted page is cut short.
        (await backend.FindCandidatesAsync(ReadOnlyMemory<float>.Empty, "[]<>P /\\ x' = y", seeded, SearchMode.Lexical, CancellationToken.None)).Lexical.ShouldBeEmpty();
        var pasted = string.Join(' ', Enumerable.Range(1, 400).Select(i => $"word{i}")) + " zebra";
        (await backend.FindCandidatesAsync(ReadOnlyMemory<float>.Empty, pasted, seeded, SearchMode.Lexical, CancellationToken.None)).Lexical.ShouldBeEmpty();

        (await backend.FindCandidatesAsync(ReadOnlyMemory<float>.Empty, "the", seeded, SearchMode.Lexical, CancellationToken.None)).Lexical.ShouldBeEmpty();
    }

    [Fact]
    public async Task Lexical_keeps_an_excluded_phrase_whole_and_reads_no_exclusion_into_code()
    {
        int[] seeded = [alphaId, betaId];

        var without = await backend.FindCandidatesAsync(ReadOnlyMemory<float>.Empty, "zebra -\"painted overnight\"", seeded, SearchMode.Lexical, CancellationToken.None);
        (await backend.LoadChunksAsync(without.Lexical, CancellationToken.None)).Single().Content.ShouldContain("Zebra stripes");

        // "(-stripes)" and "f(x)-stripes" ask about the word; read as exclusions they returned everything but it.
        foreach (var query in new[] { "zebra (-stripes)", "zebra f(x)-stripes" })
        {
            var hits = await backend.FindCandidatesAsync(ReadOnlyMemory<float>.Empty, query, seeded, SearchMode.Lexical, CancellationToken.None);
            (await backend.LoadChunksAsync(hits.Lexical, CancellationToken.None))[0].Content.ShouldContain("Zebra stripes", customMessage: query);
        }

        // The digit of an expression is not looked up: every seeded heading path holds a 1.
        (await backend.FindCandidatesAsync(ReadOnlyMemory<float>.Empty, "x' = x - 1", seeded, SearchMode.Lexical, CancellationToken.None)).Lexical.ShouldBeEmpty();

        // Forty rows of a pasted table were thousands of terms: seconds in the database, or an error above its limit.
        var row = string.Join(',', Enumerable.Range(1, 300).Select(i => $"cell{i}"));
        var table = string.Join(' ', Enumerable.Repeat(row, 40));
        var watch = System.Diagnostics.Stopwatch.StartNew();
        (await backend.FindCandidatesAsync(ReadOnlyMemory<float>.Empty, table, seeded, SearchMode.Lexical, CancellationToken.None)).Lexical.ShouldBeEmpty();
        watch.Elapsed.ShouldBeLessThan(TimeSpan.FromSeconds(5));
    }

    [Fact]
    public async Task Lexical_takes_a_word_with_a_sign_inside_it_as_that_word()
    {
        var gammaId = await Seed("search-gamma", "Gamma", ["The k-means algorithm groups points.", "This means that the learning rate falls.", "We ran an A/B test on disk I/O.", "Plan B is a test on disk."]);
        try
        {
            int[] seeded = [gammaId];
            (await Found("k-means")).ShouldBe(["The k-means algorithm groups points."]);
            (await Found("\"k-means\" algorithm")).ShouldBe(["The k-means algorithm groups points."]);
            (await Found("means -k-means")).ShouldBe(["This means that the learning rate falls."]);
            // Passages with some of the words follow the one with all of them.
            (await Found("A/B test"))[0].ShouldBe("We ran an A/B test on disk I/O.");
            (await Found("disk I/O"))[0].ShouldBe("We ran an A/B test on disk I/O.");
            (await Found("\"A/B\"")).ShouldBe(["We ran an A/B test on disk I/O."]);

            async Task<string[]> Found(string query)
            {
                var hits = await backend.FindCandidatesAsync(ReadOnlyMemory<float>.Empty, query, seeded, SearchMode.Lexical, CancellationToken.None);
                return [.. (await backend.LoadChunksAsync(hits.Lexical, CancellationToken.None)).Select(chunk => chunk.Content)];
            }
        }
        finally
        {
            await store.DeleteBookAsync("search-gamma", CancellationToken.None);
        }
    }

    [Fact]
    public async Task Hybrid_returns_both_lists_from_one_call_and_loads_chunks_in_the_requested_order()
    {
        var target = Embed("search-beta", 1, 0, "Zebra stripes confuse predators.");
        var both = await backend.FindCandidatesAsync(target.Embedding, "pelicans", null, SearchMode.Hybrid, CancellationToken.None);
        both.Dense[0].ShouldBe(target.Chunk.Id);
        both.Lexical.Count.ShouldBe(1);

        var ids = new[] { both.Lexical[0], both.Dense[0], "missing-id" };
        var loaded = await backend.LoadChunksAsync(ids, CancellationToken.None);
        loaded.Select(c => c.Id).ShouldBe([both.Lexical[0], both.Dense[0]]);
        loaded[0].Content.ShouldContain("Pelicans");
        loaded[0].BookTitle.ShouldBe("Alpha");

        (await backend.LoadChunksAsync([], CancellationToken.None)).ShouldBeEmpty();
        await Should.ThrowAsync<ArgumentException>(() => backend.FindCandidatesAsync(ReadOnlyMemory<float>.Empty, "q", null, SearchMode.Hybrid, CancellationToken.None));
    }

    [Fact]
    public async Task Lexical_parses_the_query_in_the_language_of_each_book()
    {
        var polish = await Seed("search-polish", "Polska", ["Procesy uczenia sieci neuronowych wymagają danych.", "Zupełnie inny akapit o pogodzie."], "pl");
        var german = await Seed("search-german", "Deutsch", ["Die Häuser der alten Städte stehen dicht.", "Ein anderer Absatz über das Wetter."], "de");

        // Stemmed as English these become "procesi" and "häusern", which no Polish or German chunk holds.
        (await Lexical("procesy", polish)).ShouldHaveSingleItem().ShouldContain("Procesy uczenia");
        (await Lexical("Häusern", german)).ShouldHaveSingleItem().ShouldContain("Häuser der alten");
        (await Lexical("sieci neuronowych danych", polish)).ShouldHaveSingleItem().ShouldContain("sieci neuronowych");

        // English books keep their stemmer, and one query reaches every language at once.
        (await Lexical("painting", alphaId)).ShouldHaveSingleItem().ShouldContain("painted overnight");
        (await Lexical("zebra", alphaId, betaId, polish, german)).Count.ShouldBe(2);
        (await Lexical("wall procesy", alphaId, polish)).Count.ShouldBe(2);

        async Task<List<string>> Lexical(string query, params int[] books) =>
            (await backend.LoadChunksAsync((await backend.FindCandidatesAsync(ReadOnlyMemory<float>.Empty, query, books, SearchMode.Lexical, CancellationToken.None)).Lexical, CancellationToken.None))
                .Select(c => c.Content).ToList();
    }

    private async Task<int> Seed(string slug, string title, string[] texts, string language = "en")
    {
        var bookId = await store.UpsertBookAsync(new BookMetadata(slug, title, ["Someone"], 2024, language, null, slug + ".epub", "sha-" + slug), CancellationToken.None);
        var chunks = texts.Select((text, i) => Embed(slug, 1, i, text)).ToList();
        await store.ReplaceChapterAsync(bookId, new Chapter(0, bookId, 1, "1 Only chapter", slug + "/01.md", 300, false), chunks, TextSearchConfig.For(language), CancellationToken.None);
        return bookId;
    }

    private static EmbeddedChunk Embed(string slug, int chapter, int ordinal, string text)
    {
        var headingPath = $"{slug} › 1 Only chapter";
        var embedText = headingPath + "\n\n" + text;
        var chunk = new Chunk(HeadingChunker.ChunkId(slug, chapter, ordinal, 1), ordinal, headingPath, text, embedText, 12, HeadingChunker.Sha256(embedText));
        return new EmbeddedChunk(chunk, FakeEmbeddingClient.Embed(embedText));
    }
}
