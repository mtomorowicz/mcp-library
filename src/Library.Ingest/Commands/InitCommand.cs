using System.CommandLine;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Library.Infrastructure;
using Library.Infrastructure.Conversion;
using Microsoft.Extensions.DependencyInjection;

namespace Library.Ingest.Commands;

internal static partial class InitCommand
{
    private const string Letters = "abcdefghijklmnopqrstuvwxyzABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789";

    /// <summary>Without characters that look alike, because a person types this one.</summary>
    private const string ReadableLetters = "abcdefghjkmnpqrstuvwxyz23456789";

    private const string DefaultHostname = "mcp-library.local";

    public static Command Create(IServiceProvider services)
    {
        var folder = new Option<DirectoryInfo>("--out") { Description = "The folder with the unpacked release: example.env is read there and .env written.", Required = true };
        var dataRoot = new Option<string?>("--data-root") { Description = "Folder on the host for the books and everything made from them. A full path, with forward slashes on Windows." };
        dataRoot.Validators.Add(result =>
        {
            if (result.Tokens.Count == 1 && !HostPath().IsMatch(result.Tokens[0].Value))
            {
                result.AddError($"'{result.Tokens[0].Value}' is not usable as --data-root: give a full path such as /data/library or C:/data/library, without quotes, $ or #");
            }
        });
        var dockerDesktop = new Option<bool>("--docker-desktop") { Description = "For Docker Desktop on Windows or Linux: adds docker-compose.local.yml, which keeps the database in a Docker volume. The computer's own name is the address then." };
        var hostname = new Option<string>("--hostname") { Description = "The name of this machine on the local network, which the stack announces itself: one label and .local. Not with --docker-desktop.", DefaultValueFactory = _ => DefaultHostname };
        hostname.Validators.Add(result =>
        {
            if (result.Tokens.Count == 1 && !LocalName().IsMatch(result.Tokens[0].Value))
            {
                result.AddError($"'{result.Tokens[0].Value}' is not usable as --hostname: give one label and .local, such as {DefaultHostname}");
            }
        });
        var command = new Command("init", "Write .env for a new installation, with generated passwords and token. Needs no database and no network.")
        {
            folder, dataRoot, dockerDesktop, hostname,
        };
        command.SetAction(async (parseResult, cancellationToken) =>
        {
            var directory = parseResult.GetRequiredValue(folder).FullName;
            var example = Path.Combine(directory, "example.env");
            var target = Path.Combine(directory, ".env");
            if (!File.Exists(example))
            {
                Console.Error.WriteLine("There is no example.env in the folder. Unpack the release first, and run this from where it was unpacked.");
                return 2;
            }

            if (File.Exists(target))
            {
                return Refuse();
            }

            var desktop = parseResult.GetValue(dockerDesktop);
            var name = parseResult.GetRequiredValue(hostname).TrimEnd('.').ToLowerInvariant();
            if (desktop && parseResult.GetResult(hostname) is { Implicit: false })
            {
                Console.Error.WriteLine("Docker Desktop cannot announce a name on the network, so --hostname does not go with --docker-desktop. The computer's own name is the address there.");
                return 1;
            }

            var root = parseResult.GetValue(dataRoot)?.Replace('\\', '/');
            var template = new EnvTemplate(await File.ReadAllTextAsync(example, cancellationToken));
            var token = RandomNumberGenerator.GetString(Letters, 40);
            var password = string.Join('-', Enumerable.Range(0, 4).Select(_ => RandomNumberGenerator.GetString(ReadableLetters, 4)));
            var settings = new Dictionary<string, string>
            {
                ["PG_PASSWORD"] = RandomNumberGenerator.GetString(Letters, 32),
                ["LIBRARY_TOKEN"] = token,
                ["WEB_PASSWORD"] = password,
            };
            // Secrets of the optional parts: nobody should find them set to the example's value later.
            foreach (var key in template.Placeholders)
            {
                settings.TryAdd(key, RandomNumberGenerator.GetString(Letters, 32));
            }

            if (root is not null)
            {
                settings["LIBRARY_DATA_ROOT"] = root;
            }

            if (desktop)
            {
                settings["COMPOSE_FILE"] = "docker-compose.yml,docker-compose.local.yml";
            }
            else
            {
                // A server announces its name itself; Docker Desktop gives a container no multicast, see docker-compose.mdns.yml.
                settings["COMPOSE_FILE"] = "docker-compose.yml,docker-compose.mdns.yml";
                settings["LIBRARY_HOSTNAME"] = name;
            }

            foreach (var (key, value) in settings)
            {
                if (!template.TrySet(key, value))
                {
                    Console.Error.WriteLine($"example.env does not contain {key}, so it is not the one of this release.");
                    return 2;
                }
            }

            try
            {
                await WriteAsync(target, template.ToString(), cancellationToken);
            }
            catch (IOException) when (File.Exists(target))
            {
                return Refuse();
            }

            await GiveToFolderOwnerAsync(services, directory, target, cancellationToken);
            Console.WriteLine($"""
                Wrote .env. These two are shown only now; they stay in .env.

                  Password of the web UI:  {password}
                  Token for MCP clients:   {token}

                Books and everything made from them go to {root ?? (desktop ? "the folder data next to .env" : "/data/library")} (LIBRARY_DATA_ROOT).
                The models run on {(desktop ? "the fastest GPU" : "GPU 0")}. To choose another one, list them with

                  docker run --rm --gpus all {Image()} gpus

                and put the UUID into .env as {(desktop ? "TEI_GPU_UUID" : "TEI_GPU")}.

                {(desktop
                    ? "The web UI will be at http://<this computer's name>:8322 for the other computers on your network."
                    : $"The web UI will be at http://{name}:8322 for every computer on your network: the stack announces the name itself (LIBRARY_HOSTNAME).")}

                Next: docker compose up -d
                """);
            return 0;
        });
        return command;
    }

    private static int Refuse()
    {
        Console.Error.WriteLine("There is a .env already; nothing was changed. Its passwords belong to the existing database, so edit it by hand, or move it away for a new installation.");
        return 1;
    }

    private static async Task WriteAsync(string path, string content, CancellationToken cancellationToken)
    {
        var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write };
        if (!OperatingSystem.IsWindows())
        {
            options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        }

        await using var writer = new StreamWriter(path, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false), options);
        await writer.WriteAsync(content.AsMemory(), cancellationToken);
    }

    /// <summary>The container runs as root, and a file of root's could not be edited by the person who unpacked the release.</summary>
    private static async Task GiveToFolderOwnerAsync(IServiceProvider services, string directory, string path, CancellationToken cancellationToken)
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        var result = await services.GetRequiredService<ProcessRunner>().RunAsync("chown", ["--reference", directory, path], null, TimeSpan.FromSeconds(10), cancellationToken);
        if (!result.Succeeded)
        {
            Console.Error.WriteLine($".env belongs to root, because its owner could not be changed: {result.StandardError.Trim()}");
        }
    }

    private static string Image() =>
        "ghcr.io/mtomorowicz/library-ingest:" + (ReleaseVersion.Current == "0.0.0-dev" ? "dev" : "v" + ReleaseVersion.Current);

    /// <summary>What Compose takes for a folder, not for the name of a volume, and what .env holds without quoting.</summary>
    [GeneratedRegex(@"^([A-Za-z]:[\\/]|/|\./|~/)[^'""$#\r\n]*$")]
    private static partial Regex HostPath();

    /// <summary>What mDNS is for, and nothing more: one label and <c>.local</c>.</summary>
    [GeneratedRegex(@"^[a-z0-9]([a-z0-9-]{0,61}[a-z0-9])?\.local\.?$", RegexOptions.IgnoreCase)]
    private static partial Regex LocalName();
}
