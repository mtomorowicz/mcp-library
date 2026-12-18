using Library.Core.Model;

namespace Library.Core.Abstractions;

public interface IGpuProbe
{
    /// <summary>Never fails for want of a GPU or a driver: the report is empty then.</summary>
    Task<GpuReport> ReadAsync(CancellationToken cancellationToken);
}
