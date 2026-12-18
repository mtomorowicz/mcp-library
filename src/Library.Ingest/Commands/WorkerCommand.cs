using System.CommandLine;
using Library.Infrastructure.Pipeline;
using Microsoft.Extensions.DependencyInjection;

namespace Library.Ingest.Commands;

internal static class WorkerCommand
{
    public static Command Create(IServiceProvider services)
    {
        var command = new Command("worker", "Stay running and work off the jobs that the web UI queues, one at a time. Runs as the library-worker service.");
        command.SetAction(async (_, cancellationToken) =>
        {
            if (!DatabaseGate.TryMigrate(services))
            {
                return 2;
            }

            await services.GetRequiredService<IngestWorker>().RunAsync(cancellationToken);
            return 0;
        });
        return command;
    }
}
