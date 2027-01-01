using System.Text.Json;
using Library.Core.Abstractions;
using Library.Infrastructure.Indexing;
using Library.Mcp.Tests.Hosting;
using Microsoft.Extensions.DependencyInjection;
using ModelContextProtocol;
using ModelContextProtocol.Protocol;

namespace Library.Mcp.Tests.Tools;

[Collection(McpServerTests.Name)]
public sealed class LibraryToolsTests(McpServerFixture server)
{
    private const string Alice = "alice-s-adventures-in-wonderland";

    [Fact]
    public async Task Exposes_the_five_tools_with_model_facing_descriptions_and_camel_case_parameters()
    {
        var tools = await server.Client.ListToolsAsync();

        tools.Select(t => t.Name).Order().ShouldBe(["find_related", "get_toc", "list_books", "read_section", "search_library"]);
        tools.ShouldAllBe(t => t.ProtocolTool.Annotations!.ReadOnlyHint == true && t.ProtocolTool.OutputSchema != null);
        tools.ShouldAllBe(t => t.Description != null && t.Description.Length > 80);
        var search = tools.Single(t => t.Name == "search_library");
        var properties = search.JsonSchema.GetProperty("properties");
        properties.TryGetProperty("topK", out _).ShouldBeTrue();
        properties.TryGetProperty("books", out _).ShouldBeTrue();
        properties.GetProperty("query").GetProperty("description").GetString().ShouldNotBeNull().ShouldContain("Quoted phrases");
        search.ProtocolTool.Annotations!.ReadOnlyHint.ShouldBe(true);
        search.ProtocolTool.OutputSchema.ShouldNotBeNull();
        tools.Single(t => t.Name == "list_books").JsonSchema.GetProperty("properties").TryGetProperty("tag", out _).ShouldBeTrue();
    }

    [Fact]
    public void Server_reports_the_version_it_was_built_with_including_a_pre_release_suffix()
    {
        var info = server.Client.ServerInfo.ShouldNotBeNull();
        info.Name.ShouldBe("mcp-library");
        info.Version.ShouldBe("0.0.0-dev");
    }

    [Fact]
    public void Server_instructions_describe_the_shelf_without_naming_titles_so_they_stay_short_on_a_large_shelf()
    {
        var instructions = server.Client.ServerInstructions.ShouldNotBeNull();

        instructions.ShouldStartWith("A private library of 2 technical books");
        instructions.ShouldNotContain("Alice's Adventures in Wonderland");
        instructions.ShouldContain("call search_library first; for current facts, versions and news use the web");
        instructions.ShouldContain("library://index");
    }

    [Fact]
    public async Task Search_returns_located_hits_with_excerpts_as_structured_content()
    {
        var result = await server.Client.CallToolAsync("search_library", new Dictionary<string, object?> { ["query"] = "rabbit hole", ["mode"] = "lexical", ["topK"] = 3 });

        result.IsError.ShouldNotBe(true);
        var json = Structured(result);
        json.GetProperty("mode").GetString().ShouldBe("lexical");
        var hits = json.GetProperty("hits").EnumerateArray().ToList();
        hits.Count.ShouldBeInRange(1, 3);
        // The test reranker scores by shared words, so the order among Alice chunks is not asserted; the location fields are.
        hits.ShouldAllBe(h => h.GetProperty("book").GetString() == Alice);
        hits.ShouldContain(h => h.GetProperty("chapter").GetInt32() == 1 && h.GetProperty("headingPath").GetString()!.Contains("Rabbit", StringComparison.Ordinal));
        hits.ShouldAllBe(h => h.GetProperty("chunkOrdinal").GetInt32() >= 0 && h.GetProperty("score").ValueKind == JsonValueKind.Number);
        hits.Single(h => h.GetProperty("chapter").GetInt32() == 1 && h.GetProperty("chunkOrdinal").GetInt32() == 0)
            .GetProperty("citation").GetString().ShouldBe("Alice's Adventures in Wonderland, ch. 1");
        hits.ShouldAllBe(h => h.GetProperty("citation").GetString()!.StartsWith("Alice's Adventures in Wonderland, ch. " + h.GetProperty("chapter").GetInt32(), StringComparison.Ordinal));
        hits.ShouldAllBe(h => h.GetProperty("excerpt").GetString()!.Length <= 1_200);
        hits.ShouldAllBe(h => h.GetProperty("url").GetString() == $"{LibraryMcpFactory.ReaderUrl}/books/{Alice}/{h.GetProperty("chapter").GetInt32()}?chunk={h.GetProperty("chunkOrdinal").GetInt32()}#hit");
        hits.ShouldContain(h => h.GetProperty("excerpt").GetString()!.Contains("rabbit", StringComparison.OrdinalIgnoreCase));
        json.GetProperty("reranked").GetBoolean().ShouldBeTrue();
        // The test reranker counts shared words, so a hit with both words scores 2 or more.
        json.GetProperty("confidence").GetString().ShouldBe("high");
        var matched = json.GetProperty("booksMatched").EnumerateArray().ToList();
        matched.ShouldContain(b => b.GetProperty("slug").GetString() == Alice && b.GetProperty("hits").GetInt32() >= hits.Count);
        matched.ShouldAllBe(b => b.GetProperty("bestScore").ValueKind == JsonValueKind.Number && b.GetProperty("title").GetString()!.Length > 0);
    }

    [Fact]
    public async Task Search_returns_at_most_three_hits_per_book_so_a_second_book_gets_a_say()
    {
        var result = await server.Client.CallToolAsync("search_library", new Dictionary<string, object?> { ["query"] = "a long time ago in a great space", ["topK"] = 10 });

        var json = Structured(result);
        var hits = json.GetProperty("hits").EnumerateArray().ToList();
        hits.Count.ShouldBeGreaterThan(0);
        hits.GroupBy(h => h.GetProperty("book").GetString()).ShouldAllBe(g => g.Count() <= 3);
        var matched = json.GetProperty("booksMatched").EnumerateArray().Select(b => b.GetProperty("hits").GetInt32()).ToList();
        matched.Sum().ShouldBeGreaterThanOrEqualTo(hits.Count);
    }

    [Fact]
    public async Task Search_rejects_an_unknown_book_with_the_nearest_slugs_in_the_error_text()
    {
        var result = await server.Client.CallToolAsync("search_library", new Dictionary<string, object?> { ["query"] = "tea party", ["books"] = new[] { "alice" } });

        result.IsError.ShouldBe(true);
        var text = Text(result);
        text.ShouldContain("alice");
        text.ShouldContain(Alice);
    }

    [Fact]
    public async Task Search_can_be_kept_to_the_books_with_a_tag_and_names_the_tags_in_use_for_one_no_book_has()
    {
        await SetTagsAsync("flatland", "maths", "fiction");
        try
        {
            var query = "a long time ago in a great space";
            var tagged = Structured(await server.Client.CallToolAsync("search_library", new Dictionary<string, object?> { ["query"] = query, ["tag"] = "Maths", ["topK"] = 6 }));
            var hits = tagged.GetProperty("hits").EnumerateArray().ToList();
            // One book is left, so its best passages are not capped at three.
            hits.Count.ShouldBe(6);
            hits.ShouldAllBe(h => h.GetProperty("book").GetString() == "flatland");

            var both = Structured(await server.Client.CallToolAsync("search_library", new Dictionary<string, object?> { ["query"] = query, ["tag"] = "maths", ["books"] = new[] { "flatland", Alice } }));
            both.GetProperty("hits").EnumerateArray().ShouldAllBe(h => h.GetProperty("book").GetString() == "flatland");

            var neither = await server.Client.CallToolAsync("search_library", new Dictionary<string, object?> { ["query"] = query, ["tag"] = "maths", ["books"] = new[] { Alice } });
            neither.IsError.ShouldBe(true);
            Text(neither).ShouldContain("None of the books given carries the tag 'maths'");
            Text(neither).ShouldNotContain("(Parameter");

            var unknown = await server.Client.CallToolAsync("search_library", new Dictionary<string, object?> { ["query"] = query, ["tag"] = "cooking" });
            unknown.IsError.ShouldBe(true);
            Text(unknown).ShouldContain("No book carries the tag 'cooking'; tags in use: fiction, maths");
        }
        finally
        {
            await SetTagsAsync("flatland");
        }
    }

    private async Task SetTagsAsync(string slug, params string[] tags)
    {
        await using var connection = new Npgsql.NpgsqlConnection(server.ConnectionString);
        await connection.OpenAsync();
        await using var command = new Npgsql.NpgsqlCommand("UPDATE book SET tags = @tags WHERE slug = @slug", connection);
        command.Parameters.AddWithValue("tags", tags);
        command.Parameters.AddWithValue("slug", slug);
        (await command.ExecuteNonQueryAsync()).ShouldBe(1);
    }

    [Theory]
    [InlineData(LibraryMcpFactory.HashedEmbeddingClient.Outage)]
    [InlineData(LibraryMcpFactory.HashedEmbeddingClient.Hang)]
    [InlineData(LibraryMcpFactory.HashedEmbeddingClient.OpenCircuit)]
    public async Task Search_explains_an_embedding_outage_and_points_at_lexical_mode_which_still_works(string outage)
    {
        var query = "rabbit hole " + outage;

        var hybrid = await server.Client.CallToolAsync("search_library", new Dictionary<string, object?> { ["query"] = query });
        hybrid.IsError.ShouldBe(true);
        Text(hybrid).ShouldContain("embedding server is unavailable");
        Text(hybrid).ShouldContain("lexical");

        var lexical = await server.Client.CallToolAsync("search_library", new Dictionary<string, object?> { ["query"] = query, ["mode"] = "lexical" });
        lexical.IsError.ShouldNotBe(true);
    }

    [Fact]
    public async Task Search_reads_code_in_a_query_as_code_and_says_when_exact_words_cannot_help()
    {
        // A minus between two words is arithmetic, not "without the next word".
        var arithmetic = await server.Client.CallToolAsync("search_library", new Dictionary<string, object?> { ["query"] = "Alice - rabbit", ["mode"] = "lexical" });
        arithmetic.IsError.ShouldNotBe(true);
        arithmetic.StructuredContent!.Value.GetProperty("hits").GetArrayLength().ShouldBeGreaterThan(0);

        // Operators only: found by meaning, with no words for the other half of the search.
        var hybrid = await server.Client.CallToolAsync("search_library", new Dictionary<string, object?> { ["query"] = "[]<>P /\\ x' = y" });
        hybrid.IsError.ShouldNotBe(true);

        var lexical = await server.Client.CallToolAsync("search_library", new Dictionary<string, object?> { ["query"] = "[]<>P /\\ x' = y", ["mode"] = "lexical" });
        lexical.IsError.ShouldBe(true);
        Text(lexical).ShouldContain("no word to look up");
        Text(lexical).ShouldContain("hybrid");
    }

    [Theory]
    [InlineData("topK", 0)]
    [InlineData("topK", 21)]
    [InlineData("mode", "fuzzy")]
    public async Task Search_rejects_bad_arguments_with_a_readable_message(string name, object value)
    {
        var result = await server.Client.CallToolAsync("search_library", new Dictionary<string, object?> { ["query"] = "x", [name] = value });

        result.IsError.ShouldBe(true);
        Text(result).ShouldContain(name);
    }

    [Fact]
    public async Task Read_section_returns_the_chapter_markdown_and_truncates_at_the_token_budget()
    {
        var whole = Structured(await server.Client.CallToolAsync("read_section", new Dictionary<string, object?> { ["book"] = Alice, ["chapter"] = 1 }));
        whole.GetProperty("chapterTitle").GetString().ShouldNotBeNull().ShouldContain("Rabbit");
        whole.GetProperty("truncatedAtChunk").ValueKind.ShouldBe(JsonValueKind.Null);
        whole.GetProperty("markdown").GetString().ShouldNotBeNull().ShouldContain("<!-- chunk 0 ");

        var cut = Structured(await server.Client.CallToolAsync("read_section", new Dictionary<string, object?> { ["book"] = Alice, ["chapter"] = 1, ["maxTokens"] = 700 }));
        cut.GetProperty("truncatedAtChunk").GetInt32().ShouldBeGreaterThan(0);
        cut.GetProperty("tokens").GetInt32().ShouldBeLessThanOrEqualTo(whole.GetProperty("tokens").GetInt32());

        var range = Structured(await server.Client.CallToolAsync("read_section", new Dictionary<string, object?> { ["book"] = Alice, ["chapter"] = 1, ["fromChunk"] = 1, ["toChunk"] = 1 }));
        range.GetProperty("fromChunk").GetInt32().ShouldBe(1);
        range.GetProperty("toChunk").GetInt32().ShouldBe(1);
    }

    [Fact]
    public async Task Related_passages_come_from_the_other_books_nearest_first_and_from_the_same_book_when_asked()
    {
        var hit = Structured(await server.Client.CallToolAsync("search_library", new Dictionary<string, object?> { ["query"] = "rabbit hole", ["mode"] = "lexical", ["topK"] = 1 }))
            .GetProperty("hits").EnumerateArray().First();
        var source = new Dictionary<string, object?> { ["book"] = Alice, ["chapter"] = hit.GetProperty("chapter").GetInt32(), ["chunk"] = hit.GetProperty("chunkOrdinal").GetInt32() };

        var related = Structured(await server.Client.CallToolAsync("find_related", source));

        related.GetProperty("book").GetString().ShouldBe(Alice);
        related.GetProperty("citation").GetString().ShouldBe(hit.GetProperty("citation").GetString());
        var hits = related.GetProperty("hits").EnumerateArray().ToList();
        hits.Count.ShouldBe(3);
        hits.ShouldAllBe(h => h.GetProperty("book").GetString() == "flatland");
        var scores = hits.Select(h => h.GetProperty("score").GetDouble()).ToList();
        scores.ShouldBe(scores.OrderByDescending(s => s).ToList());
        scores.ShouldAllBe(s => s > 0 && s <= 1);
        hits.ShouldAllBe(h => h.GetProperty("citation").GetString()!.StartsWith("Flatland", StringComparison.Ordinal) && h.GetProperty("excerpt").GetString()!.Length > 0);
        hits.ShouldAllBe(h => h.GetProperty("url").GetString()!.StartsWith(LibraryMcpFactory.ReaderUrl + "/books/flatland/", StringComparison.Ordinal));

        var within = Structured(await server.Client.CallToolAsync("find_related", new Dictionary<string, object?>(source) { ["sameBook"] = true, ["topK"] = 6 }))
            .GetProperty("hits").EnumerateArray().ToList();
        within.Count.ShouldBe(6);
        within.GroupBy(h => h.GetProperty("book").GetString()).ShouldAllBe(g => g.Count() <= 3);
        within.ShouldContain(h => h.GetProperty("book").GetString() == Alice);
        within.ShouldNotContain(h => h.GetProperty("book").GetString() == Alice
            && h.GetProperty("chapter").GetInt32() == (int)source["chapter"]! && h.GetProperty("chunkOrdinal").GetInt32() == (int)source["chunk"]!);
    }

    [Theory]
    [InlineData("alice", 1, 0, "closest slugs")]
    [InlineData(Alice, 99, 0, "chapters run from")]
    [InlineData(Alice, 1, 9999, "has no chunk 9999; take book, chapter and chunkOrdinal from a search hit")]
    [InlineData(Alice, 13, 0, "is kept out of search")]
    public async Task Related_passages_say_what_is_wrong_with_a_passage_that_is_not_there(string book, int chapter, int chunk, string expected)
    {
        var result = await server.Client.CallToolAsync("find_related", new Dictionary<string, object?> { ["book"] = book, ["chapter"] = chapter, ["chunk"] = chunk });

        result.IsError.ShouldBe(true);
        Text(result).ShouldContain(expected);
        Text(result).ShouldNotContain("(Parameter");
    }

    [Fact]
    public async Task Read_section_reads_a_chapter_that_is_kept_out_of_search()
    {
        var licence = Structured(await server.Client.CallToolAsync("read_section", new Dictionary<string, object?> { ["book"] = Alice, ["chapter"] = 13, ["maxTokens"] = 800 }));

        licence.GetProperty("skip").GetBoolean().ShouldBeTrue();
        licence.GetProperty("chapterTitle").GetString().ShouldNotBeNull().ShouldContain("PROJECT GUTENBERG", Case.Insensitive);
        licence.GetProperty("fromChunk").GetInt32().ShouldBe(0);
        licence.GetProperty("markdown").GetString().ShouldNotBeNull().ShouldContain("Project Gutenberg");
        var continueAt = licence.GetProperty("truncatedAtChunk").GetInt32();
        continueAt.ShouldBeGreaterThan(0);

        var rest = Structured(await server.Client.CallToolAsync("read_section", new Dictionary<string, object?> { ["book"] = Alice, ["chapter"] = 13, ["fromChunk"] = continueAt, ["maxTokens"] = 800 }));
        rest.GetProperty("fromChunk").GetInt32().ShouldBe(continueAt);

        var searched = Structured(await server.Client.CallToolAsync("read_section", new Dictionary<string, object?> { ["book"] = Alice, ["chapter"] = 1, ["maxTokens"] = 800 }));
        searched.GetProperty("skip").GetBoolean().ShouldBeFalse();
    }

    [Fact]
    public async Task Toc_carries_the_chapter_summaries_that_generate_index_wrote()
    {
        var before = Structured(await server.Client.CallToolAsync("get_toc", new Dictionary<string, object?> { ["book"] = "flatland" }));
        before.GetProperty("chapters").EnumerateArray().ShouldAllBe(c => c.GetProperty("summary").ValueKind == JsonValueKind.Null);

        var store = server.Factory.Services.GetRequiredService<ILibraryStore>();
        var book = (await store.GetBookAsync("flatland", CancellationToken.None)).ShouldNotBeNull();
        var toc = await store.GetTocAsync("flatland", CancellationToken.None);
        var first = toc.First(c => !c.Skip);
        var page = Path.Combine(server.DataRoot, BookPage.RelativePath("flatland"));
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(page)!);
            await File.WriteAllTextAsync(page, BookPage.Render(book, "A square meets a sphere.", toc, new Dictionary<int, string> { [first.Ordinal] = "How the houses and the people of Flatland look." }));

            var after = Structured(await server.Client.CallToolAsync("get_toc", new Dictionary<string, object?> { ["book"] = "flatland" }));
            var chapters = after.GetProperty("chapters").EnumerateArray().ToList();
            chapters.Single(c => c.GetProperty("ordinal").GetInt32() == first.Ordinal).GetProperty("summary").GetString().ShouldBe("How the houses and the people of Flatland look.");
            chapters.Where(c => c.GetProperty("ordinal").GetInt32() != first.Ordinal).ShouldAllBe(c => c.GetProperty("summary").ValueKind == JsonValueKind.Null);
            chapters.Count.ShouldBe(toc.Count);
        }
        finally
        {
            File.Delete(page);
        }
    }

    [Fact]
    public async Task Read_section_names_the_valid_chapter_range_for_an_unknown_chapter()
    {
        var result = await server.Client.CallToolAsync("read_section", new Dictionary<string, object?> { ["book"] = Alice, ["chapter"] = 99 });

        result.IsError.ShouldBe(true);
        Text(result).ShouldContain("chapters run from");
    }

    [Fact]
    public async Task Toc_and_book_list_describe_the_indexed_books()
    {
        var toc = Structured(await server.Client.CallToolAsync("get_toc", new Dictionary<string, object?> { ["book"] = Alice }));
        toc.GetProperty("title").GetString().ShouldNotBeNull().ShouldContain("Alice");
        var chapters = toc.GetProperty("chapters").EnumerateArray().ToList();
        chapters.Count.ShouldBe(14);
        chapters.Single(c => c.GetProperty("ordinal").GetInt32() == 1).GetProperty("chunkCount").GetInt32().ShouldBeGreaterThan(0);
        chapters.Select(c => c.GetProperty("number")).Select(n => n.ValueKind == JsonValueKind.Null ? (int?)null : n.GetInt32())
            .ShouldBe([null, 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, null]);

        var books = Structured(await server.Client.CallToolAsync("list_books", new Dictionary<string, object?>()));
        var list = books.EnumerateArray().ToList();
        list.Select(b => b.GetProperty("slug").GetString()).Order().ShouldBe([Alice, "flatland"]);
        list.ShouldAllBe(b => b.GetProperty("indexedAt").ValueKind == JsonValueKind.String);
        list.Single(b => b.GetProperty("slug").GetString() == Alice).GetProperty("chapters").GetInt32().ShouldBe(12);
        list.ShouldAllBe(b => b.GetProperty("tags").GetArrayLength() == 0 && b.GetProperty("summary").ValueKind == JsonValueKind.Null);

        var filtered = Structured(await server.Client.CallToolAsync("list_books", new Dictionary<string, object?> { ["query"] = "flat" }));
        filtered.EnumerateArray().Single().GetProperty("slug").GetString().ShouldBe("flatland");

        var byTag = Structured(await server.Client.CallToolAsync("list_books", new Dictionary<string, object?> { ["tag"] = "agents" }));
        byTag.GetArrayLength().ShouldBe(0);
    }

    [Fact]
    public async Task Index_resource_renders_the_shelf_until_an_index_file_exists()
    {
        var resources = await server.Client.ListResourcesAsync();
        resources.Single().Uri.ShouldBe("library://index");
        var templates = await server.Client.ListResourceTemplatesAsync();
        templates.Single().UriTemplate.ShouldBe("library://index/{slug}");

        var rendered = await server.Client.ReadResourceAsync("library://index");
        var markdown = rendered.Contents.OfType<TextResourceContents>().Single();
        markdown.MimeType.ShouldBe("text/markdown");
        markdown.Text.ShouldContain("# Library");
        markdown.Text.ShouldContain("- flatland — Flatland: A Romance of Many Dimensions — Edwin Abbott Abbott (1995)");
        markdown.Text.ShouldNotContain("- ch. 1:");

        var indexFile = Path.Combine(server.DataRoot, "index", "INDEX.md");
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(indexFile)!);
            await File.WriteAllTextAsync(indexFile, "# Generated index\n\n<!-- generated earlier; 2 books -->\n\n- flatland [maths] \u2014 A square meets a sphere.\n- removed-since \u2014 A book taken off the shelf.\n");
            var generated = (await server.Client.ReadResourceAsync("library://index")).Contents.OfType<TextResourceContents>().Single().Text;
            generated.ShouldStartWith("# Generated index\n\n<!-- generated earlier; 2 books -->\n\n- flatland [maths] \u2014 A square meets a sphere.\n");

            // The file is as old as its last generate-index run: a book indexed since is listed, one removed since is not.
            generated.ShouldContain("- " + Alice + " \u2014 Alice's Adventures in Wonderland");
            generated.ShouldNotContain("removed-since");
        }
        finally
        {
            File.Delete(indexFile);
        }
    }

    [Fact]
    public async Task Book_resource_renders_the_chapters_until_a_page_exists_and_rejects_an_unknown_slug()
    {
        var rendered = await server.Client.ReadResourceAsync("library://index/flatland");
        var text = rendered.Contents.OfType<TextResourceContents>().Single().Text;
        text.ShouldStartWith("# Flatland: A Romance of Many Dimensions");
        text.ShouldContain("slug: `flatland`");
        text.ShouldContain("## Chapters");
        text.ShouldContain("- ch. 2:");

        var pageFile = Path.Combine(server.DataRoot, "index", "books", "flatland.md");
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(pageFile)!);
            await File.WriteAllTextAsync(pageFile, "# Generated page\n");
            (await server.Client.ReadResourceAsync("library://index/flatland")).Contents.OfType<TextResourceContents>().Single().Text.ShouldStartWith("# Generated page");
        }
        finally
        {
            File.Delete(pageFile);
        }

        var ex = await Should.ThrowAsync<McpException>(async () => await server.Client.ReadResourceAsync("library://index/flatlnd"));
        ex.Message.ShouldContain("flatland");
    }

    private static JsonElement Structured(CallToolResult result)
    {
        result.IsError.ShouldNotBe(true, Text(result));
        result.StructuredContent.ShouldNotBeNull();
        return JsonSerializer.SerializeToElement(result.StructuredContent);
    }

    private static string Text(CallToolResult result) => string.Join("\n", result.Content.OfType<TextContentBlock>().Select(c => c.Text));
}
