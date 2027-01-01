using Library.Core.Chunking;
using Library.Core.Model;
using Library.Core.Search;
using Library.Core.Tokenization;
using Library.Infrastructure.Configuration;
using Library.Infrastructure.Conversion;
using Library.Infrastructure.Markdown;
using Library.Infrastructure.Postgres;
using Library.Infrastructure.Search;
using Library.Infrastructure.Tests.Indexing;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Npgsql;

namespace Library.Infrastructure.Tests.Search;

[Collection(Postgres.SharedPostgres.Name)]
public sealed class SectionReaderTests(Postgres.PostgresFixture postgres) : IAsyncLifetime
{
    private const string Slug = "reader-book";
    private readonly string dataRoot = Directory.CreateTempSubdirectory("reader-test-").FullName;
    private NpgsqlDataSource dataSource = null!;
    private SectionReader reader = null!;

    public async Task InitializeAsync()
    {
        DapperTypeHandlers.Register();
        var builder = new NpgsqlDataSourceBuilder(postgres.ConnectionString);
        builder.UseVector();
        dataSource = builder.Build();
        new MigrationRunner(Options.Create(new LibraryOptions { ConnectionString = postgres.ConnectionString }), NullLogger<MigrationRunner>.Instance).Run();
        var store = new PostgresLibraryStore(dataSource);
        reader = new SectionReader(store, new HeadingChunker(new ChunkingOptions(), new BgeM3TokenCounter()), Options.Create(new LibraryOptions { DataRoot = dataRoot, ConnectionString = postgres.ConnectionString }));

        var bookId = await store.UpsertBookAsync(new BookMetadata(Slug, "Reader Book", ["R. Author"], 2024, "en", null, "r.epub", "sha-r"), CancellationToken.None);
        await store.ReplaceChapterAsync(bookId, new Chapter(0, bookId, 0, "Front matter", Slug + "/00.md", 50, true), [], "english", CancellationToken.None);
        await store.ReplaceChapterAsync(bookId, new Chapter(0, bookId, 3, "References", Slug + "/03-references.md", 50, true), [], "english", CancellationToken.None);
        await store.ReplaceChapterAsync(bookId, new Chapter(0, bookId, 4, "Index", Slug + "/../../outside.md", 50, true), [], "english", CancellationToken.None);

        // The files of the two back-matter chapters; the front matter has none, as after a shelf was moved without it.
        var directory = Directory.CreateDirectory(Path.Combine(dataRoot, "md", Slug)).FullName;
        var references = new ConvertedChapter(3, "References", "03-references.md", 50, true, null);
        var body = "# References\n\n## Books\n\n" + string.Join("\n\n", Enumerable.Range(1, 40).Select(i => $"[{i}] An author, A book about topic number {i}, a publisher in a city, and the year it came out."))
            + "\n\n## Papers\n\n" + string.Join("\n\n", Enumerable.Range(41, 40).Select(i => $"[{i}] Another author, A paper about question number {i}, in the proceedings of a conference.")) + "\n";
        await File.WriteAllTextAsync(Path.Combine(directory, references.RelativePath), ChapterFrontMatter.For(Slug, references).Render(body));
        await File.WriteAllTextAsync(Path.Combine(dataRoot, "outside.md"), "# Not the book's\n\nA file outside the book's folder.\n");
        BookManifestFile.Write(directory, new BookManifest(
            new BookMetadata(Slug, "Reader Book", ["R. Author"], 2024, "en", null, "r.epub", "sha-r"), BookFormat.Epub, "test", DateTimeOffset.UnixEpoch,
            [new ConvertedChapter(0, "Front matter", "00.md", 50, true, null), references, new ConvertedChapter(4, "Index", "../../outside.md", 50, true, null)]));
        var chunks = new[]
        {
            ("Reader Book › 2 Two", "Opening paragraph of chapter two.", 100),
            ("Reader Book › 2 Two › 2.1 First", "## 2.1 First\n\nFirst section text.", 200),
            ("Reader Book › 2 Two › 2.1 First", "More of the first section.", 150),
            ("Reader Book › 2 Two › 2.2 Second", "## 2.2 Second\n\nSecond section text.", 300),
        }.Select((c, i) => Make(i, c.Item1, c.Item2, c.Item3)).ToList();
        await store.ReplaceChapterAsync(bookId, new Chapter(0, bookId, 2, "2 Two", Slug + "/02-two.md", 750, false), chunks, "english", CancellationToken.None);
    }

    public async Task DisposeAsync()
    {
        await dataSource.DisposeAsync();
        Directory.Delete(dataRoot, recursive: true);
    }

    [Fact]
    public async Task Whole_chapter_concatenates_every_chunk_once_with_a_header_comment_each()
    {
        var section = await reader.ReadAsync(Slug, 2, null, null, null, 6000, CancellationToken.None);

        section.BookTitle.ShouldBe("Reader Book");
        section.ChapterTitle.ShouldBe("2 Two");
        (section.FromChunk, section.ToChunk, section.Tokens, section.TruncatedAtChunk).ShouldBe((0, 3, 750, null));
        section.Markdown.ShouldStartWith("<!-- chunk 0 · Reader Book › 2 Two -->\nOpening paragraph");
        section.Markdown.Split("<!-- chunk ").Length.ShouldBe(5);
        section.Markdown.ShouldContain("<!-- chunk 3 · Reader Book › 2 Two › 2.2 Second -->\n## 2.2 Second");
        section.Markdown.ShouldNotEndWith("\n");
    }

    [Fact]
    public async Task Ranges_and_the_token_cap_cut_at_chunk_boundaries_and_report_where()
    {
        var range = await reader.ReadAsync(Slug, 2, 1, 2, null, 6000, CancellationToken.None);
        (range.FromChunk, range.ToChunk, range.Tokens).ShouldBe((1, 2, 350));
        range.Markdown.ShouldNotContain("Opening paragraph");

        var capped = await reader.ReadAsync(Slug, 2, null, null, null, 320, CancellationToken.None);
        (capped.FromChunk, capped.ToChunk, capped.Tokens, capped.TruncatedAtChunk).ShouldBe((0, 1, 300, 2));

        // A single chunk above the cap is still returned, so a reader can never be starved.
        var tiny = await reader.ReadAsync(Slug, 2, 3, 3, null, 10, CancellationToken.None);
        (tiny.FromChunk, tiny.ToChunk, tiny.Tokens, tiny.TruncatedAtChunk).ShouldBe((3, 3, 300, null));
    }

    [Fact]
    public async Task Heading_path_selects_the_contiguous_run_under_that_heading()
    {
        var first = await reader.ReadAsync(Slug, 2, null, null, "2.1 first", 6000, CancellationToken.None);
        (first.FromChunk, first.ToChunk, first.Tokens).ShouldBe((1, 2, 350));

        var none = await reader.ReadAsync(Slug, 2, null, null, "2.9 Missing", 6000, CancellationToken.None);
        (none.FromChunk, none.ToChunk, none.Tokens, none.Markdown).ShouldBe((null, null, 0, ""));
    }

    [Fact]
    public async Task Unknown_book_or_chapter_fail_with_helpful_messages_and_a_skipped_chapter_is_empty()
    {
        var book = await Should.ThrowAsync<UnknownBookException>(() => reader.ReadAsync("reader-bok", 2, null, null, null, 100, CancellationToken.None));
        book.Suggestions.ShouldContain(Slug);

        var chapter = await Should.ThrowAsync<UnknownChapterException>(() => reader.ReadAsync(Slug, 9, null, null, null, 100, CancellationToken.None));
        chapter.Message.ShouldContain("from 0 to 4");

        // Its file is not there, and neither is one that book.json places outside the book's folder.
        var front = await reader.ReadAsync(Slug, 0, null, null, null, 100, CancellationToken.None);
        (front.ChapterTitle, front.FromChunk, front.Markdown, front.Skip).ShouldBe(("Front matter", null, "", true));
        var outside = await reader.ReadAsync(Slug, 4, null, null, null, 100, CancellationToken.None);
        (outside.FromChunk, outside.Markdown).ShouldBe((null, ""));
    }

    [Fact]
    public async Task A_chapter_kept_out_of_search_is_read_from_its_file_in_the_same_chunks_ranges_and_headings()
    {
        var whole = await reader.ReadAsync(Slug, 3, null, null, null, 30_000, CancellationToken.None);

        whole.Skip.ShouldBeTrue();
        whole.ChapterTitle.ShouldBe("References");
        whole.FromChunk.ShouldBe(0);
        whole.ToChunk.ShouldNotBeNull().ShouldBeGreaterThan(0);
        whole.TruncatedAtChunk.ShouldBeNull();
        whole.Markdown.ShouldStartWith("<!-- chunk 0 · Reader Book › References");
        whole.Markdown.ShouldContain("[1] An author");
        whole.Markdown.ShouldContain("[80] Another author, A paper");
        whole.Markdown.ShouldNotContain("chapter_ordinal");

        // The token budget and a range work as they do for a searched chapter.
        var capped = await reader.ReadAsync(Slug, 3, null, null, null, 100, CancellationToken.None);
        capped.TruncatedAtChunk.ShouldBe(1);
        var next = await reader.ReadAsync(Slug, 3, capped.TruncatedAtChunk, null, null, 30_000, CancellationToken.None);
        next.FromChunk.ShouldBe(1);
        next.Markdown.ShouldNotContain("[1] An author");
        next.Markdown.ShouldContain("[80] Another author");

        // The chunker decides where the passages end; the first section is the first passages.
        var books = await reader.ReadAsync(Slug, 3, null, null, "references › books", 30_000, CancellationToken.None);
        books.FromChunk.ShouldBe(0);
        books.ToChunk.ShouldNotBeNull().ShouldBeLessThan(whole.ToChunk.Value);
        books.Markdown.ShouldContain("[1] An author");
        books.Markdown.ShouldNotContain("[80] Another author");

        (await reader.ReadAsync(Slug, 2, null, null, null, 6000, CancellationToken.None)).Skip.ShouldBeFalse();
    }

    [Fact]
    public async Task A_chapter_that_book_json_has_moved_since_the_index_was_made_is_not_read_under_the_old_title()
    {
        // resplit found a chapter in front of the references: address 3 in book.json is that chapter now, and index has not run.
        var directory = Path.Combine(dataRoot, "md", Slug);
        var conclusions = new ConvertedChapter(3, "11 Conclusions", "03-11-conclusions.md", 50, false, null);
        var references = new ConvertedChapter(4, "References", "04-references.md", 50, true, null);
        await File.WriteAllTextAsync(Path.Combine(directory, conclusions.RelativePath), ChapterFrontMatter.For(Slug, conclusions).Render("# 11 Conclusions\n\nWhat the book concludes.\n"));
        BookManifestFile.Write(directory, new BookManifest(
            new BookMetadata(Slug, "Reader Book", ["R. Author"], 2024, "en", null, "r.epub", "sha-r"), BookFormat.Epub, "test", DateTimeOffset.UnixEpoch, [conclusions, references]));

        var moved = await reader.ReadAsync(Slug, 3, null, null, null, 6000, CancellationToken.None);

        (moved.ChapterTitle, moved.Skip, moved.FromChunk, moved.Markdown).ShouldBe(("References", true, null, ""));
    }

    private static EmbeddedChunk Make(int ordinal, string headingPath, string content, int tokens)
    {
        var embedText = headingPath + "\n\n" + content;
        var chunk = new Chunk(HeadingChunker.ChunkId(Slug, 2, ordinal, 1), ordinal, headingPath, content, embedText, tokens, HeadingChunker.Sha256(embedText));
        return new EmbeddedChunk(chunk, FakeEmbeddingClient.Embed(embedText));
    }
}
