using System.Text.RegularExpressions;
using Library.Core.Abstractions;
using Library.Core.Model;
using Library.Infrastructure.Conversion;
using Microsoft.Extensions.DependencyInjection;

namespace Library.Ingest.Tests;

[Collection(SharedIngestCli.Name)]
public sealed partial class CommandTests(IngestCliFixture cli)
{
    [Fact]
    public async Task Usage_report_shows_calls_per_day_top_queries_and_the_two_shares()
    {
        var log = cli.Services.GetRequiredService<IUsageLog>();
        var t0 = new DateTimeOffset(2032, 5, 1, 10, 0, 0, TimeSpan.Zero);
        var key = "client:cli-usage-" + Guid.NewGuid().ToString("N")[..6];
        await log.RecordAsync(new ToolCall(t0, key, "claude-code", "2.0", ToolCall.Initialize, "{}", null, null, 0, false), CancellationToken.None);
        await log.RecordAsync(new ToolCall(t0.AddMinutes(1), key, null, null, "search_library", """{"query": "Flatland dimensions"}""", 900, """[{"slug":"flatland","bestScore":0.91}]""", 150, false, "2025-06-18"), CancellationToken.None);
        await log.RecordAsync(new ToolCall(t0.AddMinutes(3), key, null, null, "read_section", """{"book": "flatland", "chapter": 2}""", 5000, null, 20, false, "2025-06-18"), CancellationToken.None);
        await log.RecordAsync(new ToolCall(t0.AddMinutes(5), key, null, null, "search_library", """{"query": "who is the square"}""", 900, """[{"slug":"flatland","bestScore":0.7}]""", 150, false), CancellationToken.None);

        await log.RecordAsync(new ToolCall(t0.AddMinutes(6), "web:" + key, ToolCall.WebUi, null, "search_library", """{"query": "typed by a person"}""", 900, null, 150, false), CancellationToken.None);

        var (exit, output) = await cli.RunAsync("usage", "--since", "2032-05-01");

        exit.ShouldBe(0, output);
        output.ShouldContain("3 tool calls, 1 sessions");
        output.ShouldNotContain("typed by a person");
        output.ShouldContain("web UI: 1 searches, 0 chapters opened (not counted above)");
        var withUi = await cli.RunAsync("usage", "--since", "2032-05-01", "--include-ui");
        withUi.Output.ShouldContain("4 tool calls, 1 sessions");
        withUi.Output.ShouldContain("typed by a person");
        output.ShouldContain("2032-05-01  search_library       2");
        output.ShouldContain("2025-06-18           2");
        output.ShouldContain("unknown              1");
        output.ShouldContain("flatland dimensions");
        output.ShouldContain("search_library followed by read_section within 10 min in the same session: 1 of 2 (50");
        output.ShouldContain("sessions with no library call: 0 of 1 (0");

        var audit = Path.Combine(cli.DataRoot, "eval", "candidates-test.md");
        (exit, output) = await cli.RunAsync("usage", "--candidates", "--since", "2032-05-01", "--audit", audit);
        exit.ShouldBe(0, output);
        // The fixture captures stderr too, where the summary line follows the JSON.
        var drafts = System.Text.Json.JsonDocument.Parse(output[output.IndexOf('[', StringComparison.Ordinal)..(output.LastIndexOf(']') + 1)]).RootElement.EnumerateArray().ToList();
        var dimensions = drafts.Single(d => d.GetProperty("query").GetString() == "Flatland dimensions");
        dimensions.GetProperty("source").GetString().ShouldBe("usage");
        dimensions.GetProperty("accept")[0].GetProperty("book").GetString().ShouldBe("flatland");
        dimensions.GetProperty("accept")[0].GetProperty("chapter").GetInt32().ShouldBe(2);
        var square = drafts.Single(d => d.GetProperty("query").GetString() == "who is the square");
        square.GetProperty("accept").GetArrayLength().ShouldBe(0);
        square.GetProperty("note").GetString()!.ShouldContain("flatland (0.70)");
        File.ReadAllText(audit).ShouldContain("| Flatland dimensions | 1 |");

        (exit, output) = await cli.RunAsync("usage", "--since", "2040-01-01");
        exit.ShouldBe(0);
        output.ShouldContain("0 tool calls, 0 sessions");
    }

    [Fact]
    public async Task Index_then_status_then_rerun_then_reindex()
    {
        var (exit, output) = await cli.RunAsync("index");
        exit.ShouldBe(0);
        output.ShouldContain("alice-s-adventures-in-wonderland");
        output.ShouldContain("flatland");
        var alice = Row(output, "alice-s-adventures-in-wonderland");
        alice["chunks"].ShouldBeGreaterThan(30);
        alice["embedded"].ShouldBe(alice["chunks"]);

        Directory.CreateDirectory(Path.Combine(cli.DataRoot, "index"));
        await File.WriteAllTextAsync(Path.Combine(cli.DataRoot, "index", "INDEX.md"), "# Library\n\n- alice [classic-ai] — A catalogue entry.\n- flatland [classic-ai] — Another one.\n");
        (exit, output) = await cli.RunAsync("status");
        exit.ShouldBe(0);
        output.ShouldMatch(@"index/INDEX\.md: \d+ tokens, 4 lines");
        var line = output.Split('\n').Single(l => l.StartsWith("alice-s-adventures-in-wonderland", StringComparison.Ordinal));
        line.ShouldContain("epub");
        line.ShouldContain("12/14");
        line.ShouldContain("bge-m3");
        line.ShouldNotContain("not indexed");

        (exit, output) = await cli.RunAsync("index", "--book", "flatland");
        exit.ShouldBe(0);
        Row(output, "flatland").ShouldSatisfyAllConditions(r => r["embedded"].ShouldBe(0), r => r["reused"].ShouldBe(0), r => r["unchanged"].ShouldBe(r["chunks"]));

        (exit, output) = await cli.RunAsync("index", "--book", "no-such-book");
        exit.ShouldBe(2);

        (exit, output) = await cli.RunAsync("reindex", "--reason", "model");
        exit.ShouldBe(0);
        output.ShouldContain("reason: model");
        Row(output, "flatland")["embedded"].ShouldBe(Row(output, "flatland")["chunks"]);

        (exit, _) = await cli.RunAsync("reindex", "--reason", "boredom");
        exit.ShouldNotBe(0);

        var store = cli.Services.GetRequiredService<ILibraryStore>();
        (await store.GetIndexStatusAsync(CancellationToken.None)).ShouldAllBe(s => s.ChaptersWithoutChunks == 0);
    }

    [Fact]
    public async Task Search_prints_ranked_hits_and_rejects_unknown_books_with_suggestions()
    {
        (await cli.RunAsync("index")).ExitCode.ShouldBe(0);

        // Fake embeddings are random, so only the lexical channel is meaningful; the fake reranker scores by word overlap.
        var (exit, output) = await cli.RunAsync("search", "rabbit hole", "--mode", "lexical", "--book", "alice-s-adventures-in-wonderland", "--top", "3");
        exit.ShouldBe(0);
        var lines = output.Split('\n', StringSplitOptions.RemoveEmptyEntries);
        lines[0].ShouldStartWith(" #    score");
        var hits = lines.Where(l => l.TrimStart().StartsWith('1') || l.TrimStart().StartsWith('2') || l.TrimStart().StartsWith('3')).Where(l => l.Contains("alice-s-adventures-in-wonderland", StringComparison.Ordinal)).ToList();
        hits.Count.ShouldBeInRange(1, 3);
        hits[0].ShouldContain("  1 ");
        output.ShouldContain("Rabbit", Case.Insensitive);

        (exit, output) = await cli.RunAsync("search", "zzzz qqqqq", "--mode", "lexical", "--no-rerank");
        exit.ShouldBe(0);
        output.ShouldContain("No hits");

        (exit, _) = await cli.RunAsync("search", "x", "--book", "alice-in-wonderland");
        exit.ShouldBe(2);
    }

    [Fact]
    public async Task Generate_index_writes_the_index_file_and_reports_cache_hits_on_rerun()
    {
        (await cli.RunAsync("index")).ExitCode.ShouldBe(0);

        var (exit, output) = await cli.RunAsync("generate-index", "--force");
        exit.ShouldBe(0);
        var alice = Row(output, "alice-s-adventures-in-wonderland");
        alice["chapters"].ShouldBe(12);
        alice["generated"].ShouldBe(12);
        alice["failed"].ShouldBe(0);
        var path = Path.Combine(cli.DataRoot, "index", "INDEX.md");
        output.ShouldContain("Wrote " + path);
        output.ShouldContain("generated");
        var index = await File.ReadAllTextAsync(path);
        index.ShouldContain("- alice-s-adventures-in-wonderland [classic-ai] — A catalogue entry.");
        index.ShouldContain("- flatland [classic-ai] — A catalogue entry.");
        index.ShouldNotContain("- ch. 1:");
        var page = await File.ReadAllTextAsync(Path.Combine(cli.DataRoot, "index", "books", "alice-s-adventures-in-wonderland.md"));
        page.ShouldContain("- ch. 1: CHAPTER I. Down the Rabbit-Hole — About CHAPTER I. Down the Rabbit-Hole");
        page.ShouldContain("tags: classic-ai");

        (exit, output) = await cli.RunAsync("generate-index", "--book", "flatland");
        exit.ShouldBe(0);
        Row(output, "flatland")["cached"].ShouldBe(Row(output, "flatland")["chapters"]);
        output.ShouldContain("cached");
        output.ShouldNotContain("alice-s-adventures-in-wonderland");
        (await File.ReadAllTextAsync(path)).ShouldContain("- alice-s-adventures-in-wonderland [");

        (exit, _) = await cli.RunAsync("generate-index", "--book", "no-such-book");
        exit.ShouldBe(2);
    }

    [Fact]
    public async Task Eval_scores_every_mode_over_the_query_set_and_writes_the_audit_report()
    {
        (await cli.RunAsync("index")).ExitCode.ShouldBe(0);
        var evalDir = Path.Combine(cli.DataRoot, "eval");
        Directory.CreateDirectory(evalDir);
        var queries = Path.Combine(evalDir, "queries.json");
        await File.WriteAllTextAsync(queries, """
            [
              { "id": "q001", "query": "Down the Rabbit-Hole", "accept": [ { "book": "alice-s-adventures-in-wonderland", "chapter": 1 } ], "tags": ["alice"] },
              { "id": "q002", "query": "Advice from a Caterpillar", "books": ["alice-s-adventures-in-wonderland"], "accept": [ { "book": "alice-s-adventures-in-wonderland", "chapter": 5 } ] },
              { "id": "q003", "query": "A Mad Tea-Party", "accept": [ { "book": "alice-s-adventures-in-wonderland", "chapter": 7 } ] }
            ]
            """);

        var report = Path.Combine(evalDir, "reports", "test.md");
        var (exit, output) = await cli.RunAsync("eval", "--report", report, "--top", "5");

        exit.ShouldBe(0, output);
        output.ShouldContain("3 queries over 2 books");
        output.ShouldContain("hybrid+rerank              3/3");
        output.ShouldContain("Gate: PASS");
        var markdown = await File.ReadAllTextAsync(report);
        markdown.ShouldContain("## Summary");
        markdown.ShouldContain("### q002 — Advice from a Caterpillar");
        markdown.ShouldContain("books: alice-s-adventures-in-wonderland");
        markdown.ShouldContain("**alice-s-adventures-in-wonderland**: #1 ch 5");

        await File.WriteAllTextAsync(queries, """[ { "id": "q001", "query": "x" } ]""");
        (exit, output) = await cli.RunAsync("eval", "--report", report);
        exit.ShouldBe(2);
        output.ShouldContain("needs books or accept");
    }

    [Fact]
    public async Task Remove_drops_a_book_from_the_index_and_optionally_its_markdown()
    {
        var spare = Path.Combine(cli.DataRoot, "md", "flatland-copy");
        CopyDirectory(Path.Combine(cli.DataRoot, "md", "flatland"), spare);
        var manifest = Path.Combine(spare, "book.json");
        await File.WriteAllTextAsync(manifest, (await File.ReadAllTextAsync(manifest)).Replace("\"slug\": \"flatland\"", "\"slug\": \"flatland-copy\"", StringComparison.Ordinal));
        (await cli.RunAsync("index")).ExitCode.ShouldBe(0);
        (await cli.RunAsync("status")).Output.ShouldContain("flatland-copy");

        var (exit, output) = await cli.RunAsync("remove", "flatland-copy");
        exit.ShouldBe(0);
        output.ShouldContain("removed from the index");
        (await cli.RunAsync("status")).Output.ShouldContain("flatland-copy");
        Directory.Exists(spare).ShouldBeTrue();

        (exit, output) = await cli.RunAsync("remove", "flatland-copy", "--files");
        exit.ShouldBe(0);
        output.ShouldContain("deleted");
        Directory.Exists(spare).ShouldBeFalse();
        (await cli.RunAsync("status")).Output.ShouldNotContain("flatland-copy");

        (exit, output) = await cli.RunAsync("remove", "flatland-copy");
        exit.ShouldBe(2);
        output.ShouldContain("Nothing");
    }

    private static void CopyDirectory(string source, string target)
    {
        Directory.CreateDirectory(target);
        foreach (var file in Directory.GetFiles(source))
        {
            File.Copy(file, Path.Combine(target, Path.GetFileName(file)));
        }

        foreach (var directory in Directory.GetDirectories(source))
        {
            CopyDirectory(directory, Path.Combine(target, Path.GetFileName(directory)));
        }
    }

    [Fact]
    public async Task Convert_reports_unsupported_files_and_missing_paths()
    {
        var raw = Path.Combine(cli.DataRoot, "raw-cmd");
        Directory.CreateDirectory(raw);
        await File.WriteAllTextAsync(Path.Combine(raw, "notes.txt"), "not a book");

        var (exit, output) = await cli.RunAsync("convert", raw);
        exit.ShouldBe(0);
        output.ShouldContain("Unsupported");
        output.ShouldContain("notes.txt");

        (exit, _) = await cli.RunAsync("convert", Path.Combine(cli.DataRoot, "does-not-exist"));
        exit.ShouldBe(2);
    }

    [Fact]
    public async Task Convert_overrides_apply_to_one_file_and_a_dry_run_shows_the_chosen_slug()
    {
        var raw = Path.Combine(cli.DataRoot, "raw-override");
        Directory.CreateDirectory(raw);
        var file = Path.Combine(raw, "renamed.epub");
        File.Copy(Path.Combine(cli.FixturesRoot, "epub", "flatland.epub"), file, overwrite: true);

        // The fixture shelf already holds flatland under this hash; --force plans it again, which is what a hand-named re-import does.
        var (exit, output) = await cli.RunAsync("convert", file, "--dry-run", "--force", "--slug", "flatland-by-hand", "--title", "Flatland, Named by Hand", "--author", "E. A. Abbott");
        exit.ShouldBe(0, output);
        output.ShouldContain("would convert as flatland-by-hand", customMessage: output);

        (exit, output) = await cli.RunAsync("convert", raw, "--slug", "flatland-by-hand");
        exit.ShouldBe(2);
        output.ShouldContain("single file");
    }

    [Fact]
    [Trait("Category", "Converter")]
    public async Task Convert_turns_the_fixture_epub_into_chapters_and_a_second_run_is_a_noop()
    {
        if (ToolLocator.Find("pandoc") is null)
        {
            // Where pandoc has to be there (CI installs it and says so), passing without it would hide a broken install.
            (Environment.GetEnvironmentVariable("LIBRARY_TEST_REQUIRED_TOOLS") ?? "").ShouldNotContain("pandoc", Case.Insensitive);
            return;
        }

        var raw = Path.Combine(cli.DataRoot, "raw-epub");
        Directory.CreateDirectory(raw);
        File.Copy(Path.Combine(cli.FixturesRoot, "epub", "alice-in-wonderland.epub"), Path.Combine(raw, "alice.epub"), overwrite: true);

        var (exit, output) = await cli.RunAsync("convert", raw);
        exit.ShouldBe(0);
        // The fixture md already holds this book under the same hash, so the converter sees it as unchanged.
        output.ShouldContain("Unchanged");

        (exit, output) = await cli.RunAsync("convert", raw, "--force");
        exit.ShouldBe(0);
        output.ShouldContain("Converted");
    }

    private static Dictionary<string, int> Row(string output, string slug)
    {
        var header = output.Split('\n').First(l => l.TrimStart().StartsWith("slug", StringComparison.Ordinal));
        var row = output.Split('\n').First(l => l.StartsWith(slug, StringComparison.Ordinal));
        var names = Columns().Split(header.Trim());
        var values = Columns().Split(row.Trim());
        var result = new Dictionary<string, int>(StringComparer.Ordinal);
        for (var i = 1; i < names.Length && i < values.Length; i++)
        {
            if (int.TryParse(values[i], out var n))
            {
                result[names[i]] = n;
            }
        }

        return result;
    }

    [GeneratedRegex(@"\s+")]
    private static partial Regex Columns();

    [Fact]
    public async Task Resplit_cuts_a_pdf_book_again_from_marker_s_output_and_leaves_the_others_alone()
    {
        const string slug = "saving-and-spending";
        var directory = Directory.CreateDirectory(Path.Combine(cli.DataRoot, "md", slug)).FullName;
        try
        {
            await File.WriteAllTextAsync(
                Path.Combine(directory, "_marker.md"),
                "# Saving and Spending\n\nA small book.\n\n{1}------------------------------------------------\n\n# 1 Saving\n\nPut money aside.\n\n## 1.1 Why\n\nThe roof will leak.\n\n"
                + "{2}------------------------------------------------\n\n# 2 Spending\n\nSpend less than comes in.\n\n## 2.1 How\n\nWrite down every coin.\n");
            await File.WriteAllTextAsync(Path.Combine(directory, "01-text.md"), "# Text\n\nEverything in one chapter.\n");
            BookManifestFile.Write(directory, new BookManifest(
                new BookMetadata(slug, "Saving and Spending", ["A. Thrifty"], 1921, "en", null, "saving.pdf", "sha-of-the-pdf"),
                BookFormat.Pdf, "marker 1.0", DateTimeOffset.UnixEpoch, [new ConvertedChapter(1, "Text", "01-text.md", 9, false, null)]));

            var (exit, output) = await cli.RunAsync("resplit", "--dry-run");
            exit.ShouldBe(0, output);
            output.ShouldContain("Planned");
            output.ShouldContain("1 chapters become 3");
            output.ShouldNotContain("flatland");
            File.Exists(Path.Combine(directory, "01-text.md")).ShouldBeTrue();

            (exit, output) = await cli.RunAsync("resplit");
            exit.ShouldBe(0, output);
            output.ShouldContain("Recut");
            output.ShouldContain("! Chapter 1 \"1 Saving\" has almost no text");
            output.ShouldContain("Run index to bring search up to date");
            BookManifestFile.Read(Path.Combine(directory, "book.json")).Chapters.Select(c => (c.Ordinal, c.Title, c.SkipIndex))
                .ShouldBe([(0, "Front matter", true), (1, "1 Saving", false), (2, "2 Spending", false)]);
            File.Exists(Path.Combine(directory, "01-text.md")).ShouldBeFalse();
            File.Exists(Path.Combine(directory, "02-2-spending.md")).ShouldBeTrue();

            (exit, output) = await cli.RunAsync("resplit", "--book", slug);
            exit.ShouldBe(0, output);
            output.ShouldContain("Unchanged");
            output.ShouldNotContain("Run index");

            // An EPUB has no marker output: naming one is a mistake, and the command says what to use.
            (exit, output) = await cli.RunAsync("resplit", "--book", "flatland");
            exit.ShouldBe(1, output);
            output.ShouldContain("not a PDF; an EPUB is cut again with convert --force");
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }

        var (none, said) = await cli.RunAsync("resplit");
        none.ShouldBe(0, said);
        said.ShouldContain("No PDF books under md/");
    }
}
