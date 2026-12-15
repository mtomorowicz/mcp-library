using Library.Core.Chunking;
using Library.Core.Tokenization;

namespace Library.Core.Tests.Chunking;

public sealed class HeadingChunkerTests
{
    private static readonly BgeM3TokenCounter Tokens = new();
    private static readonly ChunkingOptions Options = new();
    private static readonly HeadingChunker Chunker = new(Options, Tokens);

    [Fact]
    public void Every_fixture_chunk_is_within_bounds_and_sizes_cluster_around_the_target()
    {
        var sizes = new List<int>();
        foreach (var (book, file, markdown) in Fixtures.Chapters())
        {
            var doc = MarkdownSections.Parse(book, file, markdown);
            var chunks = Chunker.Chunk(book, 1, doc);
            if (Tokens.Count(markdown) < Options.MinTokens)
            {
                chunks.Count.ShouldBeLessThanOrEqualTo(1);
                continue;
            }

            foreach (var chunk in chunks)
            {
                // A single atomic block (one huge code fence) may exceed the maximum; nothing else may.
                var atomic = MarkdownSections.Blocks(chunk.Content).Count == 1;
                (chunk.Tokens <= Options.MaxTokens || atomic).ShouldBeTrue($"{book}/{file} chunk {chunk.Ordinal} has {chunk.Tokens} tokens");
                chunk.Tokens.ShouldBeGreaterThanOrEqualTo(Options.MinTokens, $"{book}/{file} chunk {chunk.Ordinal}");
                chunk.Content.ShouldNotContain("\n```\n\n```");
                sizes.Add(chunk.Tokens);
            }

            chunks.Select(c => c.Ordinal).ShouldBe(Enumerable.Range(0, chunks.Count));
        }

        sizes.Count.ShouldBeGreaterThan(30);
        sizes.Sort();
        var median = sizes[sizes.Count / 2];
        median.ShouldBeInRange(Options.TargetTokens - 200, Options.TargetTokens + 100, $"{sizes.Count} chunks, sizes: {string.Join(' ', sizes)}");
    }

    [Fact]
    public void Small_sections_merge_forward_then_backward_and_large_ones_split_on_blocks()
    {
        static string Para(int n) => $"Paragraph {n}. " + string.Join(' ', Enumerable.Repeat("The quick brown fox jumps over the lazy dog near the river bank.", 10));
        var intro = Para(100) + "\n\n" + Para(101);
        var big = string.Join("\n\n", Enumerable.Range(1, 12).Select(Para));
        var markdown = $"# Chapter\n\n## A\n\nTiny.\n\n## B\n\n{intro}\n\n### B.1\n\n{big}\n\n### B.2\n\nAlso tiny.\n";

        var chunks = Chunker.Chunk("book", 3, MarkdownSections.Parse("Book", "Chapter", markdown));

        chunks[0].HeadingPath.ShouldBe("Book › Chapter");
        chunks[0].Content.ShouldStartWith("## A\n\nTiny.\n\n## B");
        var pieces = chunks.Where(c => c.HeadingPath.StartsWith("Book › Chapter › B › B.1", StringComparison.Ordinal)).ToList();
        pieces.Count.ShouldBeGreaterThan(1);
        pieces[0].EmbedText.ShouldBe("Book › Chapter › B › B.1\n\n" + pieces[0].Content);
        var lastOfFirst = MarkdownSections.Blocks(pieces[0].Content)[^1];
        pieces[1].EmbedText.ShouldStartWith("Book › Chapter › B › B.1\n\n" + lastOfFirst + "\n\n" + pieces[1].Content[..20]);
        pieces[1].Content.ShouldNotContain(lastOfFirst);
        chunks[^1].Content.ShouldEndWith("### B.2\n\nAlso tiny.");
        chunks[^1].HeadingPath.ShouldBe("Book › Chapter › B");
        chunks[^1].Content.ShouldContain("Paragraph 12.");
        chunks.Select(c => c.Ordinal).ShouldBe(Enumerable.Range(0, chunks.Count));
    }

    [Fact]
    public void Code_fences_within_the_cap_are_never_cut_when_splitting()
    {
        var code = "```python\n" + string.Join('\n', Enumerable.Range(0, 50).Select(i => $"value_{i} = compute_something({i}, {i * 2})")) + "\n```";
        var para = string.Join(' ', Enumerable.Repeat("Prose sentence about the listing above and what it does.", 20));
        var markdown = $"# C\n\n{para}\n\n{code}\n\n{para}\n\n{para}\n";

        var chunks = Chunker.Chunk("book", 1, MarkdownSections.Parse("B", "C", markdown));

        chunks.Count.ShouldBeGreaterThan(1);
        var withCode = chunks.Single(c => c.Content.Contains("value_49", StringComparison.Ordinal));
        withCode.Content.ShouldContain("```python\nvalue_0 =");
        withCode.Content.Split("```").Length.ShouldBe(3);
    }

    [Fact]
    public void A_fence_or_table_larger_than_the_cap_is_cut_by_lines_and_every_piece_stays_valid_markdown()
    {
        var listing = Enumerable.Range(0, 400).Select(i => $"value_{i} = compute_something({i}, {i * 2})").ToList();
        var code = "```python\n" + string.Join('\n', listing) + "\n```";
        var rows = Enumerable.Range(0, 300).Select(i => $"| row {i} | some cell text number {i} | {i * 3} |").ToList();
        var table = "| id | text | n |\n|---|---|---|\n" + string.Join('\n', rows);
        var markdown = $"# C\n\n## Listing\n\n{code}\n\n## Table\n\n{table}\n";

        var chunks = Chunker.Chunk("book", 1, MarkdownSections.Parse("B", "C", markdown));

        chunks.ShouldAllBe(c => c.Tokens <= Options.MaxTokens);
        var codeChunks = chunks.Where(c => c.Content.Contains("```python", StringComparison.Ordinal)).ToList();
        codeChunks.Count.ShouldBeGreaterThan(3);
        codeChunks.ShouldAllBe(c => c.Content.Split("```").Length == 3);
        string.Join('\n', codeChunks.SelectMany(c => c.Content.Split('\n').Where(l => l.StartsWith("value_", StringComparison.Ordinal)))).ShouldBe(string.Join('\n', listing));

        var tableChunks = chunks.Where(c => c.Content.Contains("| row ", StringComparison.Ordinal)).ToList();
        tableChunks.Count.ShouldBeGreaterThan(3);
        tableChunks.ShouldAllBe(c => c.Content.Contains("| id | text | n |\n|---|---|---|", StringComparison.Ordinal));
        tableChunks.Sum(c => c.Content.Split('\n').Count(l => l.StartsWith("| row ", StringComparison.Ordinal))).ShouldBe(300);
        // Continuation pieces of a listing carry no overlap: a fence is never used as context.
        codeChunks.Skip(1).ShouldAllBe(c => !c.EmbedText.Contains("```\n\n```", StringComparison.Ordinal));
    }

    [Fact]
    public void Ids_are_stable_addresses_and_hashes_follow_the_text()
    {
        const string a = "# C\n\n## One\n\n" + "Alpha beta gamma delta epsilon zeta eta theta iota kappa lambda mu nu xi omicron pi rho sigma tau upsilon phi chi psi omega. " +
                         "Alpha beta gamma delta epsilon zeta eta theta iota kappa lambda mu nu xi omicron pi rho sigma tau upsilon phi chi psi omega. " +
                         "Alpha beta gamma delta epsilon zeta eta theta iota kappa lambda mu nu xi omicron pi rho sigma tau upsilon phi chi psi omega. " +
                         "Alpha beta gamma delta epsilon zeta eta theta iota kappa lambda mu nu xi omicron pi rho sigma tau upsilon phi chi psi omega.\n";
        var b = a.Replace("omega.\n", "omega edited.\n", StringComparison.Ordinal);

        var first = Chunker.Chunk("slug", 2, MarkdownSections.Parse("B", "C", a));
        var again = Chunker.Chunk("slug", 2, MarkdownSections.Parse("B", "C", a));
        var edited = Chunker.Chunk("slug", 2, MarkdownSections.Parse("B", "C", b));

        first.Single().Id.ShouldBe(again.Single().Id);
        first.Single().ContentSha256.ShouldBe(again.Single().ContentSha256);
        edited.Single().Id.ShouldBe(first.Single().Id);
        edited.Single().ContentSha256.ShouldNotBe(first.Single().ContentSha256);
        HeadingChunker.ChunkId("slug", 2, 0, Chunker.Version).ShouldBe(first.Single().Id);
        HeadingChunker.ChunkId("slug", 2, 0, Chunker.Version + 1).ShouldNotBe(first.Single().Id);
    }

    [Fact]
    public void Long_bullet_lists_split_between_items_and_a_title_with_odd_spacing_is_still_the_title()
    {
        var items = string.Join('\n', Enumerable.Range(1, 80).Select(i => $"- Point {i}: the summary restates an idea from the chapter in a full sentence of prose."));
        var chunks = Chunker.Chunk("b", 7, MarkdownSections.Parse("Book", "7 Q&A chatbots", $"# 7  Q&A   chatbots\n\n## Summary\n\n{items}\n"));

        chunks.Count.ShouldBeGreaterThan(1);
        chunks.ShouldAllBe(c => c.Tokens <= Options.MaxTokens);
        chunks.ShouldAllBe(c => c.HeadingPath == "Book › 7 Q&A chatbots › Summary");
        chunks[1].Content.ShouldStartWith("- Point ");
    }

    [Fact]
    public void A_short_chapter_is_one_chunk_and_an_empty_one_none()
    {
        Chunker.Chunk("b", 1, MarkdownSections.Parse("B", "T", "# T\n\n## A\n\nOne line.\n\n## B\n\nTwo lines.\n")).Count.ShouldBe(1);
        Chunker.Chunk("b", 1, MarkdownSections.Parse("B", "T", "\n\n")).ShouldBeEmpty();
    }
}
