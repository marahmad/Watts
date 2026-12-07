namespace WrenoneWatts.Models;

public record ProcessMetricItem
{
    public int ProcessId { get; init; }
    public string Name { get; init; } = string.Empty;
    public double CpuPercent { get; init; }
    public ulong WorkingSetBytes { get; init; }
    public double DiskBytesPerSec { get; init; }
    public double GpuPercent { get; init; }
    public double EstimatedWatts { get; init; }
    public string FilePath { get; init; } = string.Empty;
    public int ThreadCount { get; init; }
}

public record ProcessSnapshot
{
    public int TotalProcessCount { get; init; }
    public int TotalThreadCount { get; init; }
    public int TotalHandleCount { get; init; }
    public IReadOnlyList<ProcessMetricItem> TopCpuProcesses { get; init; } = Array.Empty<ProcessMetricItem>();
    public IReadOnlyList<ProcessMetricItem> AllProcesses { get; init; } = Array.Empty<ProcessMetricItem>();
}
