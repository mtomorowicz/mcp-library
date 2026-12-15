using System.Text.RegularExpressions;
using Library.Core.Abstractions;
using Library.Infrastructure.Conversion;
using Microsoft.Extensions.DependencyInjection;

namespace Library.Ingest.Tests;

[Collection(SharedIngestCli.Name)]
public sealed partial class CommandTests(IngestCliFixture cli)
{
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

        (exit, output) = await cli.RunAsync("status");
        exit.ShouldBe(0);
        var line = output.Split('\n').Single(l => l.StartsWith("alice-s-adventures-in-wonderland", StringComparison.Ordinal));
        line.ShouldContain("epub");
        line.ShouldContain("12/13");
        line.ShouldContain("bge-m3");
        line.ShouldNotContain("not indexed");

        (exit, output) = await cli.RunAsync("index", "--book", "flatland");
        exit.ShouldBe(0);
        Row(output, "flatland")["embedded"].ShouldBe(0);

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
    [Trait("Category", "Converter")]
    public async Task Convert_turns_the_fixture_epub_into_chapters_and_a_second_run_is_a_noop()
    {
        if (ToolLocator.Find("pandoc") is null)
        {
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
}
