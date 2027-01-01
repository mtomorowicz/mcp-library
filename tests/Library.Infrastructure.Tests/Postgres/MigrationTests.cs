using Dapper;
using Library.Infrastructure.Configuration;
using Library.Infrastructure.Postgres;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Npgsql;
using Pgvector;

namespace Library.Infrastructure.Tests.Postgres;

[Collection(SharedPostgres.Name)]
public sealed class MigrationTests(PostgresFixture pg)
{
    private MigrationRunner Runner => new(
        Options.Create(new LibraryOptions { ConnectionString = pg.ConnectionString }),
        NullLogger<MigrationRunner>.Instance);

    [Fact]
    public async Task Applies_schema_once_and_is_idempotent()
    {
        Runner.Run();
        Runner.Run();

        await using var connection = new NpgsqlConnection(pg.ConnectionString);
        await connection.OpenAsync();

        var extensions = await connection.QueryAsync<string>("select extname from pg_extension");
        extensions.ShouldContain("vector");

        var tables = (await connection.QueryAsync<string>(
            "select table_name from information_schema.tables where table_schema = 'public'")).ToList();
        tables.ShouldContain("book");
        tables.ShouldContain("chapter");
        tables.ShouldContain("chunk");

        var indexes = (await connection.QueryAsync<string>("select indexname from pg_indexes where tablename = 'chunk'")).ToList();
        indexes.ShouldContain("chunk_embedding_hnsw");
        indexes.ShouldContain("chunk_tsv_gin");
        indexes.ShouldContain("chunk_chapter_ord");

        var columns = (await connection.QueryAsync<string>(
            "select column_name from information_schema.columns where table_name = 'chunk'")).ToList();
        columns.ShouldContain("content_sha256");
        columns.ShouldContain("lang");
        columns.ShouldContain("tsv");
        (await connection.QueryAsync<string>("select column_name from information_schema.columns where table_name = 'chapter'")).ShouldContain("number");

        var journal = await connection.ExecuteScalarAsync<long>("select count(*) from schemaversions");
        journal.ShouldBe(7);
    }

    [Fact]
    public async Task Chunk_row_round_trips_halfvec_and_generates_tsv()
    {
        Runner.Run();
        DapperTypeHandlers.Register();

        var builder = new NpgsqlDataSourceBuilder(pg.ConnectionString);
        builder.UseVector();
        await using var dataSource = builder.Build();
        await using var connection = await dataSource.OpenConnectionAsync();

        var bookId = await connection.ExecuteScalarAsync<int>(
            "insert into book (slug, title, source_sha256) values ('fixture-book', 'Fixture Book', 'abc') returning id");
        var chapterId = await connection.ExecuteScalarAsync<int>(
            "insert into chapter (book_id, ordinal, title, path, tokens) values (@bookId, 1, 'Feature Stores', 'fixture-book/01.md', 10) returning id",
            new { bookId });

        var values = new Half[1024];
        values[0] = (Half)1;
        await connection.ExecuteAsync(
            """
            insert into chunk (id, chapter_id, ordinal, heading_path, content, tokens, content_sha256, embedding)
            values ('c1', @chapterId, 0, 'Fixture Book › Feature Stores', 'Feature stores decouple computation from serving.', 10, 'h1', @embedding)
            """,
            new { chapterId, embedding = new HalfVector(values) });

        var matches = await connection.ExecuteScalarAsync<long>(
            "select count(*) from chunk where tsv @@ websearch_to_tsquery('english', 'feature store')");
        matches.ShouldBe(1);

        var distance = await connection.ExecuteScalarAsync<double>(
            "select embedding <=> @probe::halfvec(1024) from chunk where id = 'c1'",
            new { probe = new HalfVector(values) });
        distance.ShouldBe(0, tolerance: 1e-3);

        var stored = await connection.ExecuteScalarAsync<HalfVector>("select embedding from chunk where id = 'c1'");
        stored.ShouldNotBeNull();
        stored.ToArray().Length.ShouldBe(1024);

        await connection.ExecuteAsync("delete from book where id = @bookId", new { bookId });
    }
}
