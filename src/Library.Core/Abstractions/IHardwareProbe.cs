using Library.Core.Model;

namespace Library.Core.Abstractions;

public interface IHardwareProbe
{
    /// <summary>Never fails for want of a GPU, a driver or <c>/proc</c>: the report lacks those figures then.</summary>
    Task<HardwareReport> ReadAsync(CancellationToken cancellationToken);
}
