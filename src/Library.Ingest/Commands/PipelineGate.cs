using System.Globalization;
using Library.Core.Abstractions;
using Library.Core.Model;
using Library.Infrastructure.Postgres;
using Microsoft.Extensions.DependencyInjection;

namespace Library.Ingest.Commands;

/// <summary>Runs a command that writes to the shelf only while nothing else does: the worker, or the same command in another terminal.</summary>
internal static class PipelineGate
{
    public static async Task<int> RunAsync(IServiceProvider services, string command, Func<Task<int>> action, CancellationToken cancellationToken)
    {
        await using var lease = await services.GetRequiredService<PipelineLock>().TryAcquireAsync(cancellationToken);
        if (lease is not null)
        {
            return await action();
        }

        var job = await services.GetRequiredService<IIngestJobs>().GetRunningAsync(cancellationToken);
        Console.Error.WriteLine(job is null
            ? $"{command}: another ingest command is writing to the shelf. Run this one again when it is done."
            : string.Create(CultureInfo.InvariantCulture, $"{command}: the ingest worker is running job {job.Id} ({Describe(job)}), started {job.StartedAt:yyyy-MM-dd HH:mm} UTC. Run this command again when the job is done."));
        return 2;
    }

    private static string Describe(IngestJob job) => job.Kind == IngestJobKind.Remove
        ? "remove " + job.Payload.Slug
        : "add " + string.Join(", ", job.Payload.Files ?? []);
}
