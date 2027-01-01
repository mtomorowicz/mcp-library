using System.IO.Compression;
using System.Net;
using System.Net.Http.Json;
using System.Text;
using Library.Core.Abstractions;
using Library.Core.Model;
using Library.Infrastructure.Pipeline;
using Library.Web.Hosting;
using Microsoft.Extensions.DependencyInjection;

namespace Library.Web.Tests;

[Collection(SharedWeb.Name)]
public sealed class UploadTests(WebFixture web) : IAsyncLifetime
{
    private static readonly byte[] Pdf = Encoding.ASCII.GetBytes("%PDF-1.4\nnothing much\n%%EOF\n");

    private Shelf shelf = null!;

    private string Raw => Path.Combine(shelf.DataRoot, "raw");

    private IIngestJobs Jobs => shelf.Factory.Services.GetRequiredService<IIngestJobs>();

    // On a real socket: limits and lost connections are what Kestrel makes of them.
    public async Task InitializeAsync() => shelf = await web.CreateShelfAsync(f =>
    {
        f.Settings["Web:MaxUploadMb"] = "1";
        f.ListenOnSocket();
    });

    public Task DisposeAsync() => shelf.DisposeAsync().AsTask();

    [Fact]
    public async Task A_batch_becomes_one_job_and_its_files_lie_in_raw()
    {
        var result = await UploadAsync(("one.pdf", Pdf), ("Książka.epub", Epub("Ogniem i mieczem", "Henryk Sienkiewicz")));

        result.Files.ShouldBe([new("one.pdf", "one.pdf", null), new("Książka.epub", "Książka.epub", null)]);
        var job = (await Jobs.ListAsync(10, CancellationToken.None)).ShouldHaveSingleItem();
        job.Id.ShouldBe(result.Job!.Value);
        job.Kind.ShouldBe(IngestJobKind.Add);
        job.Payload.Files.ShouldBe(["one.pdf", "Książka.epub"]);
        (await File.ReadAllBytesAsync(Path.Combine(Raw, "one.pdf"))).ShouldBe(Pdf);
        Directory.GetDirectories(Path.Combine(Raw, ".incoming")).ShouldBeEmpty();
    }

    [Fact]
    public async Task The_content_decides_what_a_file_is_and_not_its_name()
    {
        var result = await UploadAsync(("notes.epub", Encoding.UTF8.GetBytes("just text")), ("archive.epub", Zip(("readme.txt", "no book"))), ("empty.pdf", []), ("scan.bin", Pdf));

        result.Files.Select(f => f.Error).ShouldBe(["Not an EPUB or a PDF", "Not an EPUB or a PDF", "The file is empty", null]);
        result.Files[3].StoredAs.ShouldBe("scan.bin.pdf");
        InRaw().ShouldBe(["scan.bin.pdf"]);
        (await Jobs.GetAsync(result.Job!.Value, CancellationToken.None))!.Payload.Files.ShouldBe(["scan.bin.pdf"]);
    }

    [Fact]
    public async Task A_file_over_the_limit_is_refused_and_the_rest_of_the_batch_is_not()
    {
        var big = new byte[1024 * 1024 + 1];
        Pdf.CopyTo(big, 0);

        var result = await UploadAsync(("big.pdf", big), ("small.pdf", Pdf));

        result.Files.ShouldBe([new("big.pdf", null, "Larger than 1 MB"), new("small.pdf", "small.pdf", null)]);
        InRaw().ShouldBe(["small.pdf"]);
    }

    [Fact]
    public async Task The_limit_is_per_file_and_not_the_30_MB_that_the_server_allows_a_request()
    {
        var files = Enumerable.Range(0, 40).Select(i => ($"{i:00}.pdf", (byte[])[.. Pdf, .. new byte[900_000]])).ToArray();

        var result = await UploadAsync(files);

        result.Files.ShouldAllBe(f => f.Error == null);
        InRaw().Count.ShouldBe(40);
    }

    [Fact]
    public async Task A_name_that_is_taken_is_reported_and_the_file_is_not_overwritten()
    {
        Directory.CreateDirectory(Raw);
        await File.WriteAllTextAsync(Path.Combine(Raw, "book.pdf"), "the first one");

        var result = await UploadAsync(("book.pdf", Pdf));

        result.Job.ShouldBeNull();
        result.Files.Single().Error!.ShouldContain("already has a file named book.pdf");
        (await File.ReadAllTextAsync(Path.Combine(Raw, "book.pdf"))).ShouldBe("the first one");
        (await Jobs.ListAsync(10, CancellationToken.None)).ShouldBeEmpty();

        var twice = await UploadAsync(("twin.pdf", Pdf), ("twin.pdf", Pdf));
        twice.Files.Count(f => f.StoredAs is not null).ShouldBe(1);
    }

    [Fact]
    public async Task A_file_that_cannot_be_put_in_raw_is_reported_and_the_rest_of_the_batch_is_still_queued()
    {
        // A folder of that name: it is not a file that is "already there", and nothing can be moved onto it.
        Directory.CreateDirectory(Path.Combine(Raw, "blocked.pdf"));

        var result = await UploadAsync(("first.pdf", Pdf), ("blocked.pdf", Pdf), ("last.pdf", Pdf));

        result.Files.Select(f => f.StoredAs).ShouldBe(["first.pdf", null, "last.pdf"]);
        result.Files[1].Error.ShouldNotBeNull().ShouldStartWith("Could not be stored");
        (await Jobs.GetAsync(result.Job!.Value, CancellationToken.None))!.Payload.Files.ShouldBe(["first.pdf", "last.pdf"]);
        InRaw().ShouldBe(["first.pdf", "last.pdf"]);
        Directory.GetDirectories(Path.Combine(Raw, ".incoming")).ShouldBeEmpty();
    }

    [Theory]
    [InlineData("../../evil.pdf", "evil.pdf")]
    [InlineData("..\\..\\evil.pdf", "evil.pdf")]
    [InlineData("/etc/passwd", "passwd.pdf")]
    [InlineData("C:\\Windows\\evil.pdf", "evil.pdf")]
    [InlineData("..", "book.pdf")]
    [InlineData(".hidden.pdf", "hidden.pdf")]
    [InlineData("nul.pdf", "_nul.pdf")]
    public async Task A_name_never_leads_out_of_raw(string given, string stored)
    {
        var before = Everything();

        var result = await UploadAsync((given, Pdf));

        result.Files.Single().StoredAs.ShouldBe(stored);
        InRaw().ShouldBe([stored]);
        Everything().Except(before).ShouldAllBe(p => p.StartsWith(Raw, StringComparison.Ordinal));
    }

    [Fact]
    public async Task An_interrupted_upload_leaves_nothing_behind_not_even_the_files_that_were_complete()
    {
        using var request = await RequestAsync(("complete.pdf", new ByteArrayContent(Pdf)), ("cut.pdf", new BrokenContent(Pdf)));

        await Should.ThrowAsync<Exception>(() => shelf.Browser.SendAsync(request));

        // The server notices the lost connection on its own time.
        await EventuallyAsync(() => Directory.Exists(Path.Combine(Raw, ".incoming")) && Directory.GetDirectories(Path.Combine(Raw, ".incoming")).Length == 0);
        InRaw().ShouldBeEmpty();
        (await Jobs.ListAsync(10, CancellationToken.None)).ShouldBeEmpty();
    }

    [Fact]
    public async Task What_a_killed_process_left_is_cleaned_up_and_a_running_upload_is_not()
    {
        var old = Directory.CreateDirectory(Path.Combine(Raw, ".incoming", "old"));
        var current = Directory.CreateDirectory(Path.Combine(Raw, ".incoming", "current"));
        old.LastWriteTimeUtc = DateTime.UtcNow.AddDays(-2);

        await UploadAsync(("one.pdf", Pdf));

        Directory.Exists(old.FullName).ShouldBeFalse();
        Directory.Exists(current.FullName).ShouldBeTrue();
    }

    [Fact]
    public async Task When_the_job_cannot_be_queued_the_files_do_not_stay_in_raw()
    {
        await UploadAsync(("first.pdf", Pdf));
        using var request = await RequestAsync(("second.pdf", new ByteArrayContent(Pdf)));
        await WebFixture.ExecuteAsync(shelf.Database, "ALTER TABLE ingest_job RENAME TO gone");

        using var response = await shelf.Browser.SendAsync(request);

        response.StatusCode.ShouldBe(HttpStatusCode.InternalServerError);
        InRaw().ShouldBe(["first.pdf"]);
    }

    [Fact]
    public async Task An_upload_needs_the_sign_in_and_the_token_of_the_page()
    {
        using var stranger = shelf.Factory.CreateBrowser();
        using var form = new MultipartFormDataContent { { new ByteArrayContent(Pdf), "files", "a.pdf" } };
        (await stranger.PostAsync(UploadEndpoint.Path, form)).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);

        using var forged = new MultipartFormDataContent { { new ByteArrayContent(Pdf), "files", "a.pdf" } };
        (await shelf.Browser.PostAsync(UploadEndpoint.Path, forged)).StatusCode.ShouldBe(HttpStatusCode.BadRequest);

        using var request = await RequestAsync(("a.pdf", new ByteArrayContent(Pdf)));
        request.Headers.Remove(UploadEndpoint.TokenHeader);
        request.Headers.Add(UploadEndpoint.TokenHeader, "made-up");
        (await shelf.Browser.SendAsync(request)).StatusCode.ShouldBe(HttpStatusCode.BadRequest);

        // An empty token is no token: with it the body would be read whole as a form before it is refused.
        using var empty = await RequestAsync(("a.pdf", new ByteArrayContent(Pdf)));
        empty.Headers.Remove(UploadEndpoint.TokenHeader);
        empty.Headers.TryAddWithoutValidation(UploadEndpoint.TokenHeader, "").ShouldBeTrue();
        (await shelf.Browser.SendAsync(empty)).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        Directory.Exists(Raw).ShouldBeFalse();
    }

    [Fact]
    public async Task A_second_copy_of_a_book_is_reported_with_the_slug_of_the_first()
    {
        // The same title and author in a file with other bytes; a duplicate is found before any converter runs.
        await UploadAsync(("alice-again.epub", Epub("Alice's Adventures in Wonderland", "Lewis Carroll")));
        (await shelf.Factory.Services.GetRequiredService<IngestWorker>().RunNextAsync(CancellationToken.None)).ShouldBeTrue();

        var book = (await Jobs.ListAsync(1, CancellationToken.None)).Single().Report!.Books.Single();
        book.Outcome.ShouldBe(IngestOutcome.Duplicate);
        book.Slug.ShouldBe(WebFixture.Alice);

        var html = WebUtility.HtmlDecode(await shelf.Browser.GetStringAsync("/add"));
        html.ShouldContain($"not added, the same book as <a href=\"/books/{WebFixture.Alice}\">");
        html.ShouldContain("fix?file=alice-again.epub");
    }

    private async Task<UploadResult> UploadAsync(params (string Name, byte[] Content)[] files)
    {
        using var request = await RequestAsync(files.Select(f => (f.Name, (HttpContent)new ByteArrayContent(f.Content))).ToArray());
        using var response = await shelf.Browser.SendAsync(request);
        response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        return (await response.Content.ReadFromJsonAsync<UploadResult>())!;
    }

    private async Task<HttpRequestMessage> RequestAsync(params (string Name, HttpContent Content)[] files)
    {
        var form = new MultipartFormDataContent();
        foreach (var (name, content) in files)
        {
            // The way a browser writes it: UTF-8 between the quotes.
            content.Headers.TryAddWithoutValidation("Content-Disposition", $"form-data; name=\"files\"; filename=\"{name}\"");
            form.Add(content);
        }

        // HttpClient writes header values as Latin-1 unless told otherwise.
        form.HeaderEncodingSelector = (_, _) => Encoding.UTF8;
        var request = new HttpRequestMessage(HttpMethod.Post, UploadEndpoint.Path) { Content = form };
        request.Headers.Add(UploadEndpoint.TokenHeader, WebFactory.TokenIn(await shelf.Browser.GetStringAsync("/add")));
        return request;
    }

    private List<string?> InRaw() => Directory.Exists(Raw) ? Directory.GetFiles(Raw).Select(Path.GetFileName).Order(StringComparer.Ordinal).ToList() : [];

    private HashSet<string> Everything() => Directory.GetFiles(Path.GetDirectoryName(shelf.DataRoot)!, "evil*").Concat(Directory.GetFiles(shelf.DataRoot, "*", SearchOption.AllDirectories)).ToHashSet(StringComparer.Ordinal);

    private static async Task EventuallyAsync(Func<bool> condition)
    {
        for (var deadline = DateTime.UtcNow.AddSeconds(20); !condition(); await Task.Delay(20))
        {
            DateTime.UtcNow.ShouldBeLessThan(deadline);
        }
    }

    private static byte[] Epub(string title, string author) => Zip(
        ("mimetype", "application/epub+zip"),
        ("META-INF/container.xml", """<container version="1.0" xmlns="urn:oasis:names:tc:opendocument:xmlns:container"><rootfiles><rootfile full-path="content.opf" media-type="application/oebps-package+xml"/></rootfiles></container>"""),
        ("content.opf", $"""<package xmlns="http://www.idpf.org/2007/opf" version="3.0"><metadata xmlns:dc="http://purl.org/dc/elements/1.1/"><dc:title>{title}</dc:title><dc:creator>{author}</dc:creator><dc:language>en</dc:language></metadata><manifest/><spine/></package>"""));

    private static byte[] Zip(params (string Name, string Content)[] entries)
    {
        using var stream = new MemoryStream();
        using (var zip = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var (name, content) in entries)
            {
                using var writer = new StreamWriter(zip.CreateEntry(name).Open());
                writer.Write(content);
            }
        }

        return stream.ToArray();
    }

    /// <summary>Sends the start of a file and then loses the connection.</summary>
    private sealed class BrokenContent(byte[] start) : HttpContent
    {
        protected override async Task SerializeToStreamAsync(Stream stream, TransportContext? context)
        {
            await stream.WriteAsync(start);
            await stream.FlushAsync();
            throw new IOException("cable pulled");
        }

        protected override bool TryComputeLength(out long length)
        {
            length = 0;
            return false;
        }
    }
}
