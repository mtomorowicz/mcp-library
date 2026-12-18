using Library.Core.Abstractions;
using Library.Core.Model;

namespace Library.Infrastructure.Hardware;

internal sealed class HardwareProbe(NvidiaSmi cards, ProcFs machine, TimeProvider clock) : IHardwareProbe
{
    public async Task<HardwareReport> ReadAsync(CancellationToken cancellationToken)
    {
        var gpus = await cards.ReadAsync(cancellationToken).ConfigureAwait(false);
        var (cpu, total, used) = machine.Read();
        return new HardwareReport(clock.GetUtcNow(), gpus, cpu, total, used);
    }
}
