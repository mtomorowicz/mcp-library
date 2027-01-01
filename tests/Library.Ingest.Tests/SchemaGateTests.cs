using Library.Infrastructure.Postgres;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace Library.Ingest.Tests;

[Collection(SharedIngestCli.Name)]
public sealed class SchemaGateTests(IngestCliFixture cli)
{
    private const string NoServer = "Host=127.0.0.1;Port=1;Database=library;Username=library;Password=x;Timeout=2";

    [Theory]
    [InlineData("status")]
    [InlineData("search", "anything")]
    [InlineData("usage")]
    public async Task A_read_on_an_empty_database_fails_and_creates_nothing(params string[] args)
    {
        var database = await cli.CreateDatabaseAsync();
        await using var services = IngestCliFixture.BuildServices(database, cli.DataRoot);

        var (exit, output) = await IngestCliFixture.RunAsync(services, args);

        exit.ShouldBe(2, output);
        output.ShouldContain("(empty) is older than this version expects (007_chapter_number)");
        (await ScalarAsync(database, "select count(*) from information_schema.tables where table_schema = 'public'")).ShouldBe(0);
    }

    [Fact]
    public async Task Eval_on_an_older_schema_names_both_versions_and_applies_nothing_while_index_migrates()
    {
        var database = await cli.CreateDatabaseAsync();
        await using var services = IngestCliFixture.BuildServices(database, cli.DataRoot);
        services.GetRequiredService<MigrationRunner>().Run();
        await ExecuteAsync(database, "drop table ingest_job, ingest_worker; alter table chapter drop column number; delete from schemaversions where scriptname like '%005_%' or scriptname like '%006_%' or scriptname like '%007_%'");
        var queries = Path.Combine(cli.DataRoot, "older-schema-queries.json");
        await File.WriteAllTextAsync(queries, """[ { "id": "q001", "query": "rabbit", "books": ["flatland"] } ]""");

        var (exit, output) = await IngestCliFixture.RunAsync(services, "eval", "--queries", queries);
        exit.ShouldBe(2, output);
        output.ShouldContain("(004_tool_call_protocol_version) is older than this version expects (007_chapter_number)");
        (await ScalarAsync(database, "select count(*) from schemaversions")).ShouldBe(4);

        (exit, output) = await IngestCliFixture.RunAsync(services, "index", "--book", "flatland");
        exit.ShouldBe(0, output);
        (await ScalarAsync(database, "select count(*) from schemaversions")).ShouldBe(7);
    }

    [Fact]
    public async Task After_a_rollback_reads_warn_about_the_newer_schema_and_still_work()
    {
        var database = await cli.CreateDatabaseAsync();
        await using var services = IngestCliFixture.BuildServices(database, cli.DataRoot);
        services.GetRequiredService<MigrationRunner>().Run();
        await ExecuteAsync(database, "insert into schemaversions (scriptname, applied) values ('Library.Infrastructure.Postgres.Migrations.008_next.sql', now())");

        var (exit, output) = await IngestCliFixture.RunAsync(services, "status");

        exit.ShouldBe(0, output);
        output.ShouldContain("(008_next) is newer than this version expects (007_chapter_number)");
        output.ShouldContain("flatland");
    }

    [Fact]
    public async Task Arguments_help_and_convert_need_no_database()
    {
        await using var services = IngestCliFixture.BuildServices(NoServer, cli.DataRoot);

        var (exit, output) = await IngestCliFixture.RunAsync(services, "--help");
        exit.ShouldBe(0, output);
        output.ShouldContain("add");

        (exit, output) = await IngestCliFixture.RunAsync(services, "reindex", "--reason", "boredom");
        exit.ShouldNotBe(0);
        output.ShouldContain("boredom");
        output.ShouldNotContain("not available");

        (exit, output) = await IngestCliFixture.RunAsync(services, "convert", cli.FixturesRoot, "--dry-run");
        exit.ShouldBe(0, output);
        output.ShouldContain("README.md");
    }

    [Theory]
    [InlineData("status")]
    [InlineData("index")]
    [InlineData("remove", "flatland")]
    [InlineData("add")]
    public async Task An_unreachable_database_is_one_line_and_not_a_stack_trace(params string[] args)
    {
        await using var services = IngestCliFixture.BuildServices(NoServer, cli.DataRoot);

        var (exit, output) = await IngestCliFixture.RunAsync(services, args);

        exit.ShouldBe(2, output);
        output.ShouldContain("The database is not available");
        output.ShouldNotContain("   at ");
    }

    private static async Task<long> ScalarAsync(string database, string sql)
    {
        await using var connection = new NpgsqlConnection(database);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(sql, connection);
        return (long)(await command.ExecuteScalarAsync())!;
    }

    private static async Task ExecuteAsync(string database, string sql)
    {
        await using var connection = new NpgsqlConnection(database);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync();
    }
}
