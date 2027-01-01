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

    [Fact]
    public void A_long_specification_is_cut_between_definitions_not_inside_one()
    {
        // Sixty operators of five lines each, separated by blank lines, as a TLA+ module is written.
        var definitions = Enumerable.Range(1, 60).Select(i =>
            $"Step{i}(r) ==\n    /\\ state[r] = \"working{i}\"\n    /\\ state' = [state EXCEPT ![r] = \"done{i}\"]\n    /\\ UNCHANGED <<messages, clock{i}>>\n    /\\ Len(queue) < {i}");
        var markdown = "# Spec\n\nThe module.\n\n```tla\n---- MODULE Machine ----\n\n" + string.Join("\n\n", definitions) + "\n\n====\n```\n";

        var chunks = Chunker.Chunk("slug", 1, MarkdownSections.Parse("Book", "Spec", markdown));

        chunks.Count.ShouldBeGreaterThan(2);
        chunks.ShouldAllBe(c => c.Tokens <= Options.MaxTokens);
        foreach (var chunk in chunks)
        {
            var lines = chunk.Content.Split('\n').Where(l => l.Length > 0 && !l.StartsWith("```", StringComparison.Ordinal)).ToList();
            var code = lines.SkipWhile(l => !l.StartsWith("Step", StringComparison.Ordinal) && !l.StartsWith("----", StringComparison.Ordinal)).ToList();

            // Every piece starts at the head of a definition and ends with a whole one.
            code[0].ShouldNotStartWith(" ");
            (code[^1].StartsWith("    /\\ Len(queue)", StringComparison.Ordinal) || code[^1] == "====").ShouldBeTrue(code[^1]);
            chunk.Content.Count(c => c == '`').ShouldBe(6);
        }

        string.Concat(chunks.Select(c => c.Content)).Split("Step").Length.ShouldBe(61);
    }

    [Fact]
    public void Code_without_blank_lines_is_cut_in_front_of_a_line_that_starts_in_the_first_column()
    {
        var definitions = Enumerable.Range(1, 80).Select(i => $"Next{i} ==\n    \\/ A{i} /\\ x' = x + {i}\n    \\/ B{i} /\\ UNCHANGED <<x, y, z>>\n    \\/ C{i} /\\ y' \\in 1..{i}");
        var markdown = "# Spec\n\n```\n" + string.Join("\n", definitions) + "\n```\n";

        var chunks = Chunker.Chunk("slug", 1, MarkdownSections.Parse("Book", "Spec", markdown));

        chunks.Count.ShouldBeGreaterThan(1);
        chunks.ShouldAllBe(c => c.Tokens <= Options.MaxTokens);
        foreach (var lines in chunks.Select(c => c.Content.Split('\n')))
        {
            lines[1].ShouldStartWith("Next");
            lines[^2].ShouldStartWith("    \\/ C");
        }
    }

    [Fact]
    public void A_displayed_formula_larger_than_the_cap_is_cut_by_lines_and_stays_a_formula()
    {
        var rows = Enumerable.Range(1, 400).Select(i => $"x_{{{i}}}' &= x_{{{i}}} + \\mathit{{step}}_{{{i}}} \\land y_{{{i}}}' = y_{{{i}}} \\\\");
        var markdown = "# Maths\n\nA long derivation.\n\n$$\n" + string.Join("\n", rows) + "\n$$\n";

        var chunks = Chunker.Chunk("slug", 1, MarkdownSections.Parse("Book", "Maths", markdown));

        chunks.Count.ShouldBeGreaterThan(2);
        chunks.ShouldAllBe(c => c.Tokens <= Options.MaxTokens);
        chunks.Where(c => c.Content.Contains("x_{", StringComparison.Ordinal)).ShouldAllBe(c => c.Content.Split("$$").Length == 3);
    }

    [Fact]
    public void A_small_section_is_not_merged_into_a_neighbour_that_has_no_room_for_it()
    {
        var full = string.Join("\n\n", Enumerable.Range(1, 11).Select(i => string.Join(' ', Enumerable.Repeat($"Sentence number {i} of the long section goes on for a while.", 6))));
        Tokens.Count(full).ShouldBeInRange(Options.MaxTokens - 150, Options.MaxTokens - 20);
        var opening = string.Join(' ', Enumerable.Repeat("A short opening of a few words only.", 10));
        Tokens.Count(opening).ShouldBeInRange(Options.MaxTokens - Tokens.Count(full), Options.MinTokens - 1);
        var markdown = $"# Chapter\n\n{opening}\n\n## Long\n\n{full}\n";

        var chunks = Chunker.Chunk("slug", 1, MarkdownSections.Parse("Book", "Chapter", markdown));

        chunks.ShouldAllBe(c => c.Tokens <= Options.MaxTokens);
        chunks.Count.ShouldBe(2);
        chunks[1].HeadingPath.ShouldBe("Book › Chapter › Long");
    }

    [Fact]
    public void A_formula_whose_rows_start_with_a_sign_is_one_block_and_every_piece_of_a_long_one_is_a_formula()
    {
        var rows = Enumerable.Range(1, 400).Select(i => $"{(i % 2 == 0 ? "+" : "-")} x_{{{i}}} \\mathit{{step}}_{{{i}}} \\land y_{{{i}}}' = y_{{{i}}} \\\\");
        var markdown = "# Maths\n\nA long derivation.\n\n$$\n" + string.Join("\n", rows) + "\n$$\n\nAnd after it.\n";

        MarkdownSections.Blocks("before\n\n$$\n+ a\n\n- b\n$$\nafter").ShouldBe(["before", "$$\n+ a\n\n- b\n$$", "after"]);
        var chunks = Chunker.Chunk("slug", 1, MarkdownSections.Parse("Book", "Maths", markdown));

        chunks.Count.ShouldBeGreaterThan(2);
        chunks.ShouldAllBe(c => c.Tokens <= Options.MaxTokens);
        foreach (var chunk in chunks.Where(c => c.Content.Contains("x_{", StringComparison.Ordinal)))
        {
            chunk.Content.Split("$$").Length.ShouldBe(3);
            var formula = chunk.Content.Split("$$")[1].Trim('\n');
            formula.ShouldNotContain("\n\n");
            formula.Split('\n').ShouldAllBe(row => row.StartsWith('+') || row.StartsWith('-'));
        }

        string.Concat(chunks.Select(c => c.Content)).Split("x_{").Length.ShouldBe(401);
    }

    [Fact]
    public void A_listing_is_not_cut_at_a_blank_line_inside_a_body_or_in_front_of_a_brace()
    {
        var python = Enumerable.Range(1, 120).Select(i => $"def function_{i}(value):\n    result = value + {i}\n\n    print(result)\n    return result");
        var c = Enumerable.Range(1, 120).Select(i => $"static int\nfunction_{i}(int value)\n{{\n    int result = value + {i};\n    return result;\n}}");

        var pythonChunks = Chunker.Chunk("slug", 1, MarkdownSections.Parse("Book", "Code", "# Code\n\n```python\n" + string.Join("\n", python) + "\n```\n"));
        var cChunks = Chunker.Chunk("slug", 1, MarkdownSections.Parse("Book", "Code", "# Code\n\n```c\n" + string.Join("\n\n", c) + "\n```\n"));

        pythonChunks.Count.ShouldBeGreaterThan(1);
        pythonChunks.Select(chunk => chunk.Content.Split('\n')[1]).ShouldAllBe(first => first.StartsWith("def function_"));
        cChunks.Count.ShouldBeGreaterThan(1);
        cChunks.Select(chunk => chunk.Content.Split('\n')[1]).ShouldAllBe(first => first == "static int");
        cChunks.Select(chunk => chunk.Content.Split('\n')[^2]).ShouldAllBe(last => last == "}");
    }

    [Fact]
    public void Two_dollar_signs_on_a_line_that_nothing_closes_are_text_and_the_code_after_them_stays_code()
    {
        var listing = string.Join('\n', Enumerable.Range(1, 12).Select(i => $"def f{i}():\n    return {i}\n"));
        var markdown = $"The shell variable\n\n$$\n\nholds the process id.\n\n```python\n{listing}```\n\nAfter the listing.\n\n$$\na = b\n\n+ c\n$$\n";

        var blocks = MarkdownSections.Blocks(markdown);

        blocks.ShouldContain("$$");
        blocks.ShouldContain("holds the process id.");
        blocks.ShouldContain(block => block.StartsWith("```python", StringComparison.Ordinal) && block.EndsWith("```", StringComparison.Ordinal));
        blocks.ShouldContain("$$\na = b\n\n+ c\n$$");
    }
}
