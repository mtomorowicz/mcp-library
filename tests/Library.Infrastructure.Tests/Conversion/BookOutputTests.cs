using Library.Core.Tokenization;
using Library.Infrastructure.Conversion;
using Library.Infrastructure.Conversion.Epub;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace Library.Infrastructure.Tests.Conversion;

public sealed class BookOutputTests : IDisposable
{
    private readonly string root = Directory.CreateTempSubdirectory("staging-test-").FullName;

    public void Dispose() => Directory.Delete(root, recursive: true);

    [Fact]
    public async Task A_conversion_that_fails_part_way_leaves_no_book_directory_behind()
    {
        // A "pandoc" that exits non-zero for any arguments: where.exe on Windows, false elsewhere.
        var failing = OperatingSystem.IsWindows() ? Path.Combine(Environment.SystemDirectory, "where.exe") : "/bin/false";
        var converter = new EpubConverter(
            new ProcessRunner(NullLogger<ProcessRunner>.Instance),
            new BgeM3TokenCounter(),
            Options.Create(new ConversionOptions { PandocPath = failing, ToolTimeoutMinutes = 1 }),
            NullLogger<EpubConverter>.Instance);

        await Should.ThrowAsync<ToolException>(() => converter.ConvertAsync(Fixtures.Epub("flatland.epub"), root, null, CancellationToken.None));

        Directory.GetDirectories(root).Where(d => !Path.GetFileName(d).StartsWith('.')).ShouldBeEmpty();
        var staging = Path.Combine(root, ".staging");
        (!Directory.Exists(staging) || !Directory.EnumerateFileSystemEntries(staging).Any()).ShouldBeTrue();
    }

    [Fact]
    public void Commit_replaces_an_existing_directory_wholesale_and_an_orphan_is_reused_by_the_slugger()
    {
        var final = Path.Combine(root, "book");
        Directory.CreateDirectory(final);
        File.WriteAllText(Path.Combine(final, "99-stale.md"), "old");
        var staging = BookOutput.Stage(root, "book");
        File.WriteAllText(Path.Combine(staging, "01-new.md"), "new");

        // The orphan has no manifest, so the same slug is handed out instead of book-2.
        Slugger.Unique(root, "Book", "sha-x").ShouldBe("book");

        BookOutput.Commit(staging, final);

        Directory.GetFiles(final).Select(Path.GetFileName).ShouldBe(["01-new.md"]);
        Directory.Exists(Path.Combine(root, ".staging")).ShouldBeFalse();
    }
}
