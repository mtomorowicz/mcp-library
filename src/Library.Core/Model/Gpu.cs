namespace Library.Core.Model;

/// <summary>The GPUs that could be seen at one moment; an empty list means that none is visible.</summary>
public sealed record GpuReport(DateTimeOffset At, IReadOnlyList<Gpu> Gpus);

/// <summary>One card as a whole, whatever runs on it. A figure is null when the driver does not report it.</summary>
public sealed record Gpu(int Index, string Uuid, string Name, int? MemoryTotalMb, int? MemoryUsedMb, int? UtilisationPercent, int? TemperatureC);
