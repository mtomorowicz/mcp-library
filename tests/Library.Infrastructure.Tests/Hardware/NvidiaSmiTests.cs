using Library.Core.Model;
using Library.Infrastructure.Conversion;
using Library.Infrastructure.Hardware;
using Microsoft.Extensions.Logging.Abstractions;

namespace Library.Infrastructure.Tests.Hardware;

/// <summary>The outputs are captured from real machines, with the UUIDs replaced.</summary>
public sealed class NvidiaSmiTests
{
    [Fact]
    public void One_gpu() =>
        NvidiaSmi.Parse("0, GPU-11111111-1111-1111-1111-111111111111, NVIDIA GeForce RTX 3090, 24576, 4091, 20, 45\n")
            .ShouldBe([new Gpu(0, "GPU-11111111-1111-1111-1111-111111111111", "NVIDIA GeForce RTX 3090", 24576, 4091, 20, 45)]);

    [Fact]
    public void Two_gpus_with_decimal_temperatures() =>
        NvidiaSmi.Parse("0, GPU-11111111-1111-1111-1111-111111111111, NVIDIA GeForce RTX 5080, 16303, 4121, 1, 37.96\r\n1, GPU-22222222-2222-2222-2222-222222222222, NVIDIA GeForce RTX 3090, 24576, 4091, 20, 45.09\r\n")
            .ShouldBe(
            [
                new Gpu(0, "GPU-11111111-1111-1111-1111-111111111111", "NVIDIA GeForce RTX 5080", 16303, 4121, 1, 38),
                new Gpu(1, "GPU-22222222-2222-2222-2222-222222222222", "NVIDIA GeForce RTX 3090", 24576, 4091, 20, 45),
            ]);

    [Fact]
    public void A_figure_the_card_does_not_report_is_unknown() =>
        NvidiaSmi.Parse("0, GPU-11111111-1111-1111-1111-111111111111, NVIDIA T400, 2048, 100, [N/A], [Not Supported]")
            .ShouldBe([new Gpu(0, "GPU-11111111-1111-1111-1111-111111111111", "NVIDIA T400", 2048, 100, null, null)]);

    [Theory]
    [InlineData("")]
    [InlineData("bash: line 1: nvidia-smi: command not found\n")]
    [InlineData("NVIDIA-SMI has failed because it couldn't communicate with the NVIDIA driver. Make sure that the latest NVIDIA driver is installed and running.\n")]
    [InlineData("No devices were found\n")]
    public void Anything_else_is_no_gpu(string output) => NvidiaSmi.Parse(output).ShouldBeEmpty();

    [Theory]
    [InlineData("no-such-tool-anywhere")]
    // Present, but it refuses these arguments.
    [InlineData("dotnet")]
    public async Task A_missing_or_failing_tool_reports_no_gpu_and_the_time(string tool)
    {
        var before = DateTimeOffset.UtcNow;
        var probe = new NvidiaSmi(new ProcessRunner(NullLogger<ProcessRunner>.Instance), TimeProvider.System, NullLogger<NvidiaSmi>.Instance, tool);

        var report = await probe.ReadAsync(CancellationToken.None);

        report.Gpus.ShouldBeEmpty();
        report.At.ShouldBeInRange(before, DateTimeOffset.UtcNow);
    }
}
