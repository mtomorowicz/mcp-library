namespace Library.Core.Model;

/// <summary>What the whole machine was doing at one moment. No GPU visible is an empty list; a figure that cannot be read is null.</summary>
/// <param name="CpuPercent">All cores together, over the time since the reading before; the first reading has none.</param>
public sealed record HardwareReport(DateTimeOffset At, IReadOnlyList<Gpu> Gpus, int? CpuPercent = null, int? MemoryTotalMb = null, int? MemoryUsedMb = null);

/// <summary>One card as a whole, whatever runs on it. A figure is null when the driver does not report it.</summary>
public sealed record Gpu(int Index, string Uuid, string Name, int? MemoryTotalMb, int? MemoryUsedMb, int? UtilisationPercent, int? TemperatureC);
