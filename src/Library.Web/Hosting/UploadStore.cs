using System.Globalization;
using Library.Core.Model;
using Library.Infrastructure.Configuration;
using Library.Infrastructure.Conversion;
using Microsoft.Extensions.Options;

namespace Library.Web.Hosting;

/// <param name="Name">What the browser called it.</param>
/// <param name="StoredAs">Name in <c>raw/</c>; null when the file was refused.</param>
internal sealed record UploadedFile(string Name, string? StoredAs, string? Error);

/// <summary>
/// Keeps unfinished files out of the shelf's way: a batch is written to its own folder under <c>raw/.incoming/</c>, and its
/// files move to <c>raw/</c> together once the last byte has arrived.
/// </summary>
internal sealed partial class UploadStore(IOptions<LibraryOptions> library, IOptions<WebOptions> web, ILogger<UploadStore> logger)
{
    /// <summary>Longer than any upload takes; what is older was left by a process that was killed.</summary>
    private static readonly TimeSpan Abandoned = TimeSpan.FromDays(1);

    private string Raw => Path.Combine(library.Value.DataRoot, "raw");

    private string Incoming => Path.Combine(Raw, ".incoming");

    private int MaxMb => web.Value.MaxUploadMb;

    private ILogger Logger => logger;

    public Batch Open()
    {
        Directory.CreateDirectory(Incoming);
        foreach (var left in new DirectoryInfo(Incoming).EnumerateDirectories().Where(d => DateTime.UtcNow - d.LastWriteTimeUtc > Abandoned))
        {
            left.Delete(recursive: true);
            Log.Cleaned(logger, left.Name);
        }

        return new Batch(this, Directory.CreateDirectory(Path.Combine(Incoming, Guid.NewGuid().ToString("N"))).FullName);
    }

    internal sealed class Batch(UploadStore store, string folder) : IDisposable
    {
        private readonly List<(string Name, string? Part, BookFormat Format, string? Error)> received = [];

        public async Task ReceiveAsync(string? name, Stream content, CancellationToken cancellationToken)
        {
            var label = string.IsNullOrWhiteSpace(name) ? "(no name)" : name;
            var part = Path.Combine(folder, received.Count.ToString(CultureInfo.InvariantCulture));
            var limit = store.MaxMb * 1024L * 1024L;
            long size = 0;
            await using (var file = new FileStream(part, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1 << 16, FileOptions.Asynchronous))
            {
                var buffer = new byte[1 << 16];
                int read;
                while ((read = await content.ReadAsync(buffer, cancellationToken)) > 0)
                {
                    size += read;
                    // What is over the limit is still read, because the next file of the batch comes after it.
                    if (size <= limit)
                    {
                        await file.WriteAsync(buffer.AsMemory(0, read), cancellationToken);
                    }
                }
            }

            var format = size > limit ? BookFormat.Unknown : FormatSniffer.Detect(part);
            var error = size > limit ? $"Larger than {store.MaxMb} MB"
                : size == 0 ? "The file is empty"
                : format == BookFormat.Unknown ? "Not an EPUB or a PDF"
                : null;
            if (error is not null)
            {
                File.Delete(part);
            }

            received.Add((label, error is null ? part : null, format, error));
        }

        /// <summary>Moves what was accepted to <c>raw/</c>. A name that is taken there is reported, and the file that has it stays as it is.</summary>
        public IReadOnlyList<UploadedFile> Complete()
        {
            var files = new List<UploadedFile>();
            foreach (var (name, part, format, error) in received)
            {
                if (part is null)
                {
                    files.Add(new UploadedFile(name, null, error));
                    continue;
                }

                var target = UploadName.Clean(name, format);
                var path = Path.Combine(store.Raw, target);
                if (File.Exists(path))
                {
                    files.Add(new UploadedFile(name, null, $"raw/ already has a file named {target}. Rename yours if it is a different book."));
                    continue;
                }

                try
                {
                    File.Move(part, path, overwrite: false);
                    files.Add(new UploadedFile(name, target, null));
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    // One file that cannot be placed must not leave the ones before it in raw/ without a job.
                    Log.NotStored(store.Logger, ex, target);
                    files.Add(new UploadedFile(name, null, $"Could not be stored as {target}. The server log has the reason."));
                }
            }

            return files;
        }

        /// <summary>For a batch whose job could not be queued: its files would otherwise wait in <c>raw/</c> with nobody to say so.</summary>
        public void Withdraw(IEnumerable<string> stored)
        {
            foreach (var name in stored)
            {
                File.Delete(Path.Combine(store.Raw, name));
            }
        }

        public void Dispose() => Directory.Delete(folder, recursive: true);
    }

    private static partial class Log
    {
        [LoggerMessage(Level = LogLevel.Warning, Message = "The upload {Name} could not be moved to raw/")]
        public static partial void NotStored(ILogger logger, Exception exception, string name);

        [LoggerMessage(Level = LogLevel.Information, Message = "Deleted the abandoned upload {Folder}")]
        public static partial void Cleaned(ILogger logger, string folder);
    }
}
