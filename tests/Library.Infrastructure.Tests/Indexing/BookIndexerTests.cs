using Library.Core.Chunking;
using Library.Core.Model;
using Library.Core.Search;
using Library.Core.Tokenization;
using Library.Infrastructure.Configuration;
using Library.Infrastructure.Conversion;
using Library.Infrastructure.Indexing;
using Library.Infrastructure.Markdown;
using Library.Infrastructure.Postgres;
using Library.Infrastructure.Tests.Conversion;
using Library.Infrastructure.Tests.Postgres;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Npgsql;

namespace Library.Infrastructure.Tests.Indexing;

[Collection(SharedPostgres.Name)]
public sealed class BookIndexerTests(PostgresFixture postgres) : IAsyncLifetime
{
    private readonly string dataRoot = Directory.CreateTempSubdirectory("index-test-").FullName;
    private NpgsqlDataSource dataSource = null!;
    private PostgresLibraryStore store = null!;
    private FakeEmbeddingClient embedder = null!;

    public Task InitializeAsync()
    {
        var builder = new NpgsqlDataSourceBuilder(postgres.ConnectionString);
        builder.UseVector();
        dataSource = builder.Build();
        new MigrationRunner(Options.Create(new LibraryOptions { ConnectionString = postgres.ConnectionString }), NullLogger<MigrationRunner>.Instance).Run();
        store = new PostgresLibraryStore(dataSource);
        embedder = new FakeEmbeddingClient();
        CopyDirectory(Path.Combine(Fixtures.Root, "md"), Path.Combine(dataRoot, "md"));
        return Task.CompletedTask;
    }

    public async Task DisposeAsync()
    {
        await dataSource.DisposeAsync();
        Directory.Delete(dataRoot, recursive: true);
    }

    [Fact]
    public async Task Indexes_fixture_books_then_embeds_nothing_on_rerun_and_only_the_edited_chapter_after_a_change()
    {
        var indexer = Indexer("BAAI/bge-m3");

        var first = await indexer.IndexAsync(null, force: false, CancellationToken.None);
        first.Select(r => r.Slug).ShouldBe(["alice-s-adventures-in-wonderland", "flatland"]);
        var alice = first[0];
        alice.Chapters.ShouldBe(14);
        alice.Chunks.ShouldBeGreaterThan(30);
        alice.Embedded.ShouldBe(alice.Chunks);
        alice.Unchanged.ShouldBe(0);
        embedder.TextsEmbedded.ShouldBe(first.Sum(r => r.Embedded));
        embedder.Calls.ShouldBeGreaterThanOrEqualTo((int)Math.Ceiling(alice.Chunks / 32.0));

        var toc = await store.GetTocAsync("alice-s-adventures-in-wonderland", CancellationToken.None);
        toc.Count.ShouldBe(14);
        toc[0].Skip.ShouldBeTrue();
        toc[0].ChunkCount.ShouldBe(0);
        toc.Skip(1).Take(12).ShouldAllBe(t => t.ChunkCount > 0);
        toc[13].ShouldSatisfyAllConditions(t => t.Skip.ShouldBeTrue(), t => t.ChunkCount.ShouldBe(0));
        var status = (await store.GetIndexStatusAsync(CancellationToken.None)).Single(s => s.Slug == "alice-s-adventures-in-wonderland");
        status.ChaptersWithoutChunks.ShouldBe(0);
        status.EmbedModel.ShouldBe("BAAI/bge-m3");

        var sizes = await store.GetChapterSizesAsync(CancellationToken.None);
        sizes.Select(c => c.Slug).Distinct().ShouldBe((await store.ListBooksAsync(null, null, CancellationToken.None)).Select(b => b.Slug));
        sizes.Where(c => c.Slug == "alice-s-adventures-in-wonderland").Select(c => (c.Ordinal, c.Tokens, c.Skip)).ShouldBe(toc.Select(t => (t.Ordinal, t.Tokens, t.Skip)));

        // The book's own chapter numbers, apart from the ordinals; Flatland calls its chapters sections, so it has none.
        toc.Select(t => t.Number).ShouldBe([null, 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, null]);
        (await store.GetTocAsync("flatland", CancellationToken.None)).ShouldAllBe(t => t.Number == null);
        var passage = (await store.ReadChunksAsync("alice-s-adventures-in-wonderland", 7, 0, 0, CancellationToken.None)).Single();
        (passage.ChapterNumber, passage.ChapterTitle).ShouldBe((7, "CHAPTER VII. A Mad Tea-Party"));

        // A shelf indexed before the column existed has no numbers: the next run fills them and embeds nothing.
        await using (var command = dataSource.CreateCommand("UPDATE chapter SET number = NULL"))
        {
            await command.ExecuteNonQueryAsync();
        }

        var before = embedder.TextsEmbedded;
        var second = await indexer.IndexAsync(null, force: false, CancellationToken.None);
        second.Sum(r => r.Embedded).ShouldBe(0);
        second[0].Unchanged.ShouldBe(alice.Chunks);
        embedder.TextsEmbedded.ShouldBe(before);
        (await store.GetTocAsync("alice-s-adventures-in-wonderland", CancellationToken.None)).Select(t => t.Number).ShouldBe(toc.Select(t => t.Number));

        // Edit one paragraph of chapter 2: only the chunks whose text changed are embedded again, ids stay.
        var chapterTwo = Path.Combine(dataRoot, "md", "alice-s-adventures-in-wonderland", "02-chapter-ii-the-pool-of-tears.md");
        var text = await File.ReadAllTextAsync(chapterTwo);
        await File.WriteAllTextAsync(chapterTwo, text.Replace("Alice", "Alicia", StringComparison.Ordinal));
        var third = await indexer.IndexAsync("alice-s-adventures-in-wonderland", force: false, CancellationToken.None);
        third.Single().Embedded.ShouldBeGreaterThan(0);
        third.Single().Embedded.ShouldBeLessThan(alice.Chunks);
        third.Single().Chunks.ShouldBe(alice.Chunks);

        // A different embedding model invalidates every vector even though ids and hashes match.
        var fourth = await Indexer("other/model").IndexAsync("flatland", force: false, CancellationToken.None);
        fourth.Single().Embedded.ShouldBe(fourth.Single().Chunks);
        (await store.GetBookAsync("flatland", CancellationToken.None))!.EmbedModel.ShouldBe("other/model");

        // A corrected language in book.json relabels the chunks' text-search configuration without embedding anything.
        var manifestPath = Path.Combine(dataRoot, "md", "flatland", "book.json");
        await File.WriteAllTextAsync(manifestPath, (await File.ReadAllTextAsync(manifestPath)).Replace("\"language\": \"en\"", "\"language\": \"de\"", StringComparison.Ordinal));
        before = embedder.TextsEmbedded;
        var fifth = await Indexer("other/model").IndexAsync("flatland", force: false, CancellationToken.None);
        fifth.Single().Embedded.ShouldBe(0);
        embedder.TextsEmbedded.ShouldBe(before);
        (await store.GetChunkHashesAsync((await store.GetBookAsync("flatland", CancellationToken.None))!.Id, CancellationToken.None))
            .ShouldAllBe(h => h.TextSearchConfig == "german");
    }

    [Fact]
    public async Task A_book_with_a_missing_chapter_file_fails_alone_and_the_others_are_still_indexed()
    {
        var broken = Path.Combine(dataRoot, "md", "broken");
        CopyDirectory(Path.Combine(dataRoot, "md", "flatland"), broken);
        var manifestPath = Path.Combine(broken, "book.json");
        await File.WriteAllTextAsync(manifestPath, (await File.ReadAllTextAsync(manifestPath)).Replace("\"slug\": \"flatland\"", "\"slug\": \"broken\"", StringComparison.Ordinal));
        File.Delete(Directory.GetFiles(broken, "02-*.md").Single());

        var reports = await Indexer("bge-m3").IndexAsync(null, force: false, CancellationToken.None);

        var failed = reports.Single(r => r.Slug == "broken");
        failed.Error.ShouldNotBeNull();
        failed.Error.ShouldContain("FileNotFoundException");
        reports.Where(r => r.Slug != "broken").ShouldAllBe(r => r.Error == null && r.Chunks > 0);
        (await store.GetBookAsync("flatland", CancellationToken.None))!.IndexedAt.ShouldNotBeNull();
    }

    [Fact]
    public async Task A_chapter_s_number_is_the_book_s_and_never_the_one_of_the_chapter_that_had_its_address_before()
    {
        // The unnumbered interlude takes address 2, so the book's chapter 2 has address 3.
        WriteBook("shifted", [(1, "1 Types"), (2, "An Interlude"), (3, "2 Methods"), (4, "Appendix A Setup")]);

        (await Indexer("bge-m3").IndexAsync("shifted", force: false, CancellationToken.None)).Single().Error.ShouldBeNull();

        (await store.GetTocAsync("shifted", CancellationToken.None)).Select(t => (t.Ordinal, t.Number)).ShouldBe([(1, 1), (2, null), (3, 2), (4, null)]);
        var chunk = (await store.ReadChunksAsync("shifted", 3, null, null, CancellationToken.None))[0];
        chunk.ShouldSatisfyAllConditions(c => c.ChapterTitle.ShouldBe("2 Methods"), c => c.ChapterNumber.ShouldBe(2));
        Citation.Of("Shifted", chunk.ChapterNumber, chunk.ChapterTitle, chunk.HeadingPath).ShouldBe("Shifted, ch. 2");

        // The book is cut again and the run stops at the last chapter, whose text is new and cannot be embedded:
        // the chapters it did reach have their own numbers.
        WriteBook("shifted", [(1, "1 Types"), (2, "2 Methods"), (3, "An Epilogue"), (4, "Appendix B Tools")]);
        embedder.FailOn = "Appendix B Tools";

        await Should.ThrowAsync<ServiceUnavailableException>(() => Indexer("bge-m3").IndexAsync("shifted", force: false, CancellationToken.None));

        (await store.GetTocAsync("shifted", CancellationToken.None)).Take(3).Select(t => (t.Ordinal, t.Title, t.Number)).ShouldBe([(1, "1 Types", 1), (2, "2 Methods", 2), (3, "An Epilogue", null)]);
    }

    [Fact]
    public async Task A_missing_chapter_file_fails_the_book_before_any_of_it_is_written()
    {
        WriteBook("whole", [(1, "1 Types"), (2, "2 Methods"), (3, "3 Fields")]);
        (await Indexer("bge-m3").IndexAsync("whole", force: false, CancellationToken.None)).Single().Error.ShouldBeNull();
        var before = await store.GetTocAsync("whole", CancellationToken.None);

        var directory = WriteBook("whole", [(1, "A Preface"), (2, "1 Types"), (3, "2 Methods"), (4, "3 Fields")]);
        File.Delete(Path.Combine(directory, ChapterFiles.NameFor(4, "3 Fields")));

        (await Indexer("bge-m3").IndexAsync("whole", force: false, CancellationToken.None)).Single().Error.ShouldNotBeNull().ShouldContain("FileNotFoundException");

        (await store.GetTocAsync("whole", CancellationToken.None)).ShouldBe(before);

        // A book that was never indexed and cannot be read is not put on the shelf as an empty title.
        var unread = WriteBook("unread", [(1, "1 Types"), (2, "2 Methods")]);
        File.Delete(Path.Combine(unread, ChapterFiles.NameFor(2, "2 Methods")));
        (await Indexer("bge-m3").IndexAsync("unread", force: false, CancellationToken.None)).Single().Error.ShouldNotBeNull();
        (await store.GetBookAsync("unread", CancellationToken.None)).ShouldBeNull();
    }

    [Fact]
    public async Task Text_that_only_moved_to_another_address_keeps_its_vector_and_is_not_embedded_again()
    {
        WriteBook("moved", [(1, "1 Types"), (2, "2 Methods"), (3, "3 Fields")]);
        var first = (await Indexer("bge-m3").IndexAsync("moved", force: false, CancellationToken.None)).Single();
        (first.Embedded, first.Reused).ShouldBe((first.Chunks, 0));
        var methods = (await store.ReadChunksAsync("moved", 2, null, null, CancellationToken.None)).Single();
        var vector = (await store.GetEmbeddingsAsync([methods.Id], CancellationToken.None))[methods.Id].ToArray();

        // A preface is found in front of the book, as resplit does: every chapter moves one address on.
        WriteBook("moved", [(1, "A Preface"), (2, "1 Types"), (3, "2 Methods"), (4, "3 Fields")]);
        var before = embedder.TextsEmbedded;
        var second = (await Indexer("bge-m3").IndexAsync("moved", force: false, CancellationToken.None)).Single();

        second.Error.ShouldBeNull();
        (second.Chunks, second.Embedded, second.Reused, second.Unchanged).ShouldBe((4, 1, 3, 0));
        (embedder.TextsEmbedded - before).ShouldBe(1);
        var moved = (await store.ReadChunksAsync("moved", 3, null, null, CancellationToken.None)).Single();
        moved.Id.ShouldNotBe(methods.Id);
        (moved.ChapterTitle, moved.Content).ShouldBe(("2 Methods", methods.Content));
        (await store.GetEmbeddingsAsync([moved.Id], CancellationToken.None))[moved.Id].ToArray().ShouldBe(vector);
        (await store.GetEmbeddingsAsync([methods.Id], CancellationToken.None)).Count.ShouldBe(1);
        (await store.ReadChunksAsync("moved", 2, null, null, CancellationToken.None)).Single().ChapterTitle.ShouldBe("1 Types");

        // Nothing is left to do on the next run, and another model takes nothing over.
        var third = (await Indexer("bge-m3").IndexAsync("moved", force: false, CancellationToken.None)).Single();
        (third.Embedded, third.Reused, third.Unchanged).ShouldBe((0, 0, 4));
        var other = (await Indexer("other/model").IndexAsync("moved", force: false, CancellationToken.None)).Single();
        (other.Embedded, other.Reused).ShouldBe((4, 0));
        var forced = (await Indexer("other/model").IndexAsync("moved", force: true, CancellationToken.None)).Single();
        (forced.Embedded, forced.Reused).ShouldBe((4, 0));
    }

    private string WriteBook(string slug, (int Ordinal, string Title)[] chapters)
    {
        var directory = Path.Combine(dataRoot, "md", slug);
        if (Directory.Exists(directory))
        {
            Directory.Delete(directory, recursive: true);
        }

        Directory.CreateDirectory(directory);
        var converted = chapters.Select(c => new ConvertedChapter(c.Ordinal, c.Title, ChapterFiles.NameFor(c.Ordinal, c.Title), 20, false, null)).ToList();
        foreach (var chapter in converted)
        {
            File.WriteAllText(Path.Combine(directory, chapter.RelativePath), ChapterFrontMatter.For(slug, chapter).Render($"# {chapter.Title}\n\nWhat {chapter.Title} has to say about the matter.\n"));
        }

        BookManifestFile.Write(directory, new BookManifest(
            new BookMetadata(slug, "Shifted", ["A. Writer"], 1900, "en", null, slug + ".epub", "sha-of-" + slug), BookFormat.Epub, "test", DateTimeOffset.UnixEpoch, converted));
        return directory;
    }

    private BookIndexer Indexer(string model)
    {
        var tokens = new BgeM3TokenCounter();
        return new BookIndexer(
            store,
            new HeadingChunker(new ChunkingOptions(), tokens),
            new BatchEmbedder(embedder),
            Options.Create(new LibraryOptions { DataRoot = dataRoot, ConnectionString = postgres.ConnectionString }),
            Options.Create(new ModelsOptions { EmbedModel = model, EmbedUrl = new Uri("http://localhost:1"), RerankUrl = new Uri("http://localhost:2") }),
            NullLogger<BookIndexer>.Instance);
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
}
