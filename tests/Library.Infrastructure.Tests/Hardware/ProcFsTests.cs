using Library.Infrastructure.Hardware;

namespace Library.Infrastructure.Tests.Hardware;

/// <summary>The contents are captured from a container on a real machine.</summary>
public sealed class ProcFsTests : IDisposable
{
    private readonly string root = Directory.CreateTempSubdirectory("proc-test-").FullName;

    [Fact]
    public void The_load_is_what_happened_between_two_readings()
    {
        var proc = new ProcFs(root);
        Write("stat", "cpu  78509 0 12368 12000542 502 0 2626 0 0 0\ncpu0 1 2 3 4 5 6 7 8 9 10\n");
        Write("meminfo", "MemTotal:       65504812 kB\nMemFree:        1000 kB\nMemAvailable:   56122152 kB\n");

        proc.Read().ShouldBe((null, 63969, 9162));

        // 300 busy ticks and 700 idle ones, 100 of them waiting for a disk.
        Write("stat", "cpu  78709 0 12468 12001142 602 0 2626 0 0 0\n");
        proc.Read().CpuPercent.ShouldBe(30);
        proc.Read().CpuPercent.ShouldBeNull("nothing has passed since");
    }

    [Theory]
    [InlineData("")]
    [InlineData("cpu0 1 2 3 4 5 6 7 8\n")]
    [InlineData("cpu one two three four five six seven eight\n")]
    [InlineData("cpu 1 2 3\n")]
    public void Anything_else_is_no_reading(string stat) => ProcFs.ParseCpu(stat).ShouldBeNull();

    [Fact]
    public void Counters_that_start_again_give_no_figure() =>
        ProcFs.Percent(new ProcFs.CpuTime(500, 1000), new ProcFs.CpuTime(5, 10)).ShouldBeNull();

    [Fact]
    public void Without_proc_every_figure_is_missing() => new ProcFs(Path.Combine(root, "missing")).Read().ShouldBe((null, null, null));

    public void Dispose() => Directory.Delete(root, recursive: true);

    private void Write(string name, string content) => File.WriteAllText(Path.Combine(root, name), content);
}
