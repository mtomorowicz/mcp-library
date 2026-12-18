using System.CommandLine;
using System.Globalization;
using Library.Core.Abstractions;
using Microsoft.Extensions.DependencyInjection;

namespace Library.Ingest.Commands;

internal static class GpusCommand
{
    public static Command Create(IServiceProvider services)
    {
        var command = new Command("gpus", "List the NVIDIA GPUs that Docker can use, with the UUID for the GPU setting in .env. Needs no database: docker run --rm --gpus all <this image> gpus.");
        command.SetAction(async (_, cancellationToken) =>
        {
            var report = await services.GetRequiredService<IHardwareProbe>().ReadAsync(cancellationToken);
            if (report.Gpus.Count == 0)
            {
                Console.WriteLine("No GPU visible. Was the container started with --gpus all?");
                return 0;
            }

            var width = report.Gpus.Max(g => g.Name.Length);
            Console.WriteLine($"{"gpu",3}  {"uuid",-40}  {"name".PadRight(width)}  {"memory MB",-13}  {"used",5}  {"temp",5}");
            foreach (var gpu in report.Gpus)
            {
                Console.WriteLine(string.Format(
                    CultureInfo.InvariantCulture,
                    "{0,3}  {1,-40}  {2}  {3,-13}  {4,5}  {5,5}",
                    gpu.Index,
                    gpu.Uuid,
                    gpu.Name.PadRight(width),
                    $"{Figure(gpu.MemoryUsedMb, "")} / {Figure(gpu.MemoryTotalMb, "")}",
                    Figure(gpu.UtilisationPercent, " %"),
                    Figure(gpu.TemperatureC, " C")));
            }

            return 0;
        });
        return command;
    }

    private static string Figure(int? value, string unit) => value is { } known ? known.ToString(CultureInfo.InvariantCulture) + unit : "-";
}
