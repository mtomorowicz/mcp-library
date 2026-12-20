using Library.Core.Abstractions;
using Library.Core.Model;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Library.Ingest.Tests;

/// <summary>Both commands run before there is a stack, so no test here has a database or a model server.</summary>
[Collection(SharedIngestCli.Name)]
public sealed class InitCommandTests(IngestCliFixture cli) : IDisposable
{
    private readonly string folder = Directory.CreateTempSubdirectory("ingest init ").FullName;
    // An empty connection string fails the validation of the options as soon as a command asks for them.
    private readonly ServiceProvider services = IngestCliFixture.BuildServices("", "");

    private string EnvPath => Path.Combine(folder, ".env");

    public void Dispose()
    {
        services.Dispose();
        Directory.Delete(folder, recursive: true);
    }

    [Fact]
    public async Task Writes_every_required_setting_and_shows_the_password_and_the_token()
    {
        CopyExample();

        var (exit, output) = await RunAsync("init", "--out", folder);

        exit.ShouldBe(0, output);
        var env = ReadEnv();
        env["PG_PASSWORD"].Length.ShouldBe(32);
        env["LIBRARY_TOKEN"].Length.ShouldBeGreaterThanOrEqualTo(16);
        env["WEB_PASSWORD"].Length.ShouldBeGreaterThanOrEqualTo(10);
        env["COMPOSE_FILE"].ShouldBe("docker-compose.yml,docker-compose.mdns.yml");
        env["COMPOSE_PATH_SEPARATOR"].ShouldBe(",");
        env["LIBRARY_HOSTNAME"].ShouldBe("mcp-library.local");
        output.ShouldContain("http://mcp-library.local:8322");
        env.Values.ShouldAllBe(v => !v.StartsWith("change-me"));
        output.ShouldContain(env["WEB_PASSWORD"]);
        output.ShouldContain(env["LIBRARY_TOKEN"]);
        output.ShouldNotContain(env["PG_PASSWORD"]);
        output.ShouldContain("docker run --rm --gpus all ghcr.io/mtomorowicz/library-ingest:");
        // What it cannot know stays a commented default, so the defaults of the compose files apply.
        env.Keys.ShouldNotContain("LIBRARY_DATA_ROOT");
        env.Keys.ShouldNotContain("TEI_GPU");
        env.Keys.ShouldNotContain("TEI_GPU_UUID");
        // Everything but the values is the example, comments included.
        var example = await File.ReadAllLinesAsync(ExamplePath);
        var written = await File.ReadAllLinesAsync(EnvPath);
        written.Length.ShouldBe(example.Length);
        written.Where((line, i) => line != example[i]).Count().ShouldBe(6, "three secrets, the Grafana password, the compose files and the name");
        (await File.ReadAllTextAsync(EnvPath)).ShouldNotContain("\r");
    }

    [Fact]
    public async Task Two_installations_share_no_secret()
    {
        CopyExample();
        (await RunAsync("init", "--out", folder)).ExitCode.ShouldBe(0);
        var first = ReadEnv();
        File.Delete(EnvPath);
        (await RunAsync("init", "--out", folder)).ExitCode.ShouldBe(0);
        var second = ReadEnv();

        foreach (var key in new[] { "PG_PASSWORD", "LIBRARY_TOKEN", "WEB_PASSWORD", "GRAFANA_ADMIN_PASSWORD" })
        {
            second[key].ShouldNotBe(first[key], key);
        }
    }

    [Fact]
    public async Task An_existing_env_is_left_alone()
    {
        CopyExample();
        await File.WriteAllTextAsync(EnvPath, "PG_PASSWORD=mine\n");

        var (exit, output) = await RunAsync("init", "--out", folder);

        exit.ShouldBe(1, output);
        output.ShouldContain("nothing was changed");
        (await File.ReadAllTextAsync(EnvPath)).ShouldBe("PG_PASSWORD=mine\n");
    }

    [Fact]
    public async Task Docker_desktop_and_a_data_root_are_written_down()
    {
        CopyExample();

        var (exit, output) = await RunAsync("init", "--out", folder, "--docker-desktop", "--data-root", @"C:\My Books\library");

        exit.ShouldBe(0, output);
        var env = ReadEnv();
        env["COMPOSE_FILE"].ShouldBe("docker-compose.yml,docker-compose.local.yml");
        env["LIBRARY_DATA_ROOT"].ShouldBe("C:/My Books/library");
        output.ShouldContain("TEI_GPU_UUID");
        // Docker Desktop cannot announce a name, so none is written and the proxy keeps answering to every address.
        env.Keys.ShouldNotContain("LIBRARY_HOSTNAME");
        output.ShouldContain("this computer's name");
    }

    [Fact]
    public async Task Another_name_on_the_network_can_be_chosen()
    {
        CopyExample();

        var (exit, output) = await RunAsync("init", "--out", folder, "--hostname", "Shelf.local");

        exit.ShouldBe(0, output);
        ReadEnv()["LIBRARY_HOSTNAME"].ShouldBe("shelf.local");
        output.ShouldContain("http://shelf.local:8322");
    }

    [Theory]
    [InlineData("library.example.lan")]
    [InlineData("my.shelf.local")]
    [InlineData("-shelf.local")]
    [InlineData("shelf")]
    public async Task A_name_that_mdns_cannot_announce_is_refused(string name)
    {
        CopyExample();

        var (exit, output) = await RunAsync("init", "--out", folder, "--hostname", name);

        exit.ShouldBe(1, output);
        output.ShouldContain("not usable as --hostname");
        File.Exists(EnvPath).ShouldBeFalse();
    }

    [Fact]
    public async Task A_name_does_not_go_with_docker_desktop()
    {
        CopyExample();

        var (exit, output) = await RunAsync("init", "--out", folder, "--docker-desktop", "--hostname", "shelf.local");

        exit.ShouldBe(1, output);
        output.ShouldContain("does not go with --docker-desktop");
        File.Exists(EnvPath).ShouldBeFalse();
    }

    [Theory]
    [InlineData("library")]
    [InlineData("")]
    [InlineData("/data/$HOME")]
    [InlineData("/data/lib #1")]
    [InlineData("/data/library\nPG_PASSWORD=x")]
    public async Task A_data_root_that_compose_would_misread_is_refused(string path)
    {
        CopyExample();

        var (exit, output) = await RunAsync("init", "--out", folder, "--data-root", path);

        exit.ShouldBe(1, output);
        output.ShouldContain("not usable as --data-root");
        File.Exists(EnvPath).ShouldBeFalse();
    }

    [Fact]
    public async Task Without_the_example_it_says_what_to_do()
    {
        var (exit, output) = await RunAsync("init", "--out", folder);

        exit.ShouldBe(2, output);
        output.ShouldContain("Unpack the release first");
    }

    [Fact]
    public async Task An_example_of_another_release_is_refused()
    {
        await File.WriteAllTextAsync(Path.Combine(folder, "example.env"), "PG_PASSWORD=change-me\nLIBRARY_TOKEN=change-me-too\n");

        var (exit, output) = await RunAsync("init", "--out", folder);

        exit.ShouldBe(2, output);
        output.ShouldContain("does not contain WEB_PASSWORD");
        File.Exists(EnvPath).ShouldBeFalse();
    }

    [Fact]
    public async Task Gpus_lists_the_cards_with_their_uuids()
    {
        var (exit, output) = await RunAsync("gpus");

        exit.ShouldBe(0, output);
        output.ShouldContain("GPU-11111111-1111-1111-1111-111111111111");
        output.ShouldContain("Test card");
        output.ShouldContain("4091 / 24576");
    }

    [Fact]
    public async Task Gpus_without_a_card_says_so()
    {
        await using var blind = IngestCliFixture.BuildServices("", "", s =>
        {
            s.RemoveAll<IHardwareProbe>();
            s.AddSingleton<IHardwareProbe>(new NoGpu());
        });

        var (exit, output) = await IngestCliFixture.RunAsync(blind, "gpus");

        exit.ShouldBe(0, output);
        output.ShouldContain("No GPU visible");
    }

    private string ExamplePath => Path.Combine(cli.FixturesRoot, "..", "..", "deploy", "example.env");

    private void CopyExample() => File.Copy(ExamplePath, Path.Combine(folder, "example.env"));

    private Task<(int ExitCode, string Output)> RunAsync(params string[] args) => IngestCliFixture.RunAsync(services, args);

    private Dictionary<string, string> ReadEnv() => File.ReadAllLines(EnvPath)
        .Where(l => l.Length > 0 && l[0] != '#')
        .Select(l => l.Split('=', 2))
        .ToDictionary(p => p[0], p => p[1]);

    private sealed class NoGpu : IHardwareProbe
    {
        public Task<HardwareReport> ReadAsync(CancellationToken cancellationToken) => Task.FromResult(new HardwareReport(DateTimeOffset.UtcNow, []));
    }
}
