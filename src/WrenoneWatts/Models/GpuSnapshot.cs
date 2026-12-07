namespace WrenoneWatts.Models;

public record GpuSnapshot
{
    private static readonly IReadOnlyDictionary<int, double> EmptyProcessMap = new Dictionary<int, double>();

    public string Name { get; init; } = string.Empty;
    public double UtilizationPercent { get; init; }
    public double Engine3DPercent { get; init; }
    public double EngineComputePercent { get; init; }
    public double EngineVideoPercent { get; init; }
    public double EngineCopyPercent { get; init; }
    public ulong VramUsedBytes { get; init; }
    public ulong VramTotalBytes { get; init; }
    public double VramUsagePercent => VramTotalBytes > 0 ? (double)VramUsedBytes / VramTotalBytes * 100.0 : 0.0;
    public double? TemperatureCelsius { get; init; }
    public double? CoreClockMhz { get; init; }
    public double? MemoryClockMhz { get; init; }
    public double? FanSpeedPercent { get; init; }
    public double? PowerWatts { get; init; }
    public double NominalTdpWatts { get; init; } = 120.0;
    public bool IsIntegrated { get; init; }
    public string DriverVersion { get; init; } = string.Empty;
    public IReadOnlyDictionary<int, double> ProcessGpuPercent { get; init; } = EmptyProcessMap;
    public IReadOnlyDictionary<int, double> ProcessGpuWeightedLoad { get; init; } = EmptyProcessMap;
}
