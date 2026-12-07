namespace WrenoneWatts.Models;

public record MemorySnapshot
{
    public ulong TotalPhysicalBytes { get; init; }
    public ulong AvailablePhysicalBytes { get; init; }
    public ulong UsedPhysicalBytes => TotalPhysicalBytes > AvailablePhysicalBytes ? TotalPhysicalBytes - AvailablePhysicalBytes : 0;
    public double UsagePercent => TotalPhysicalBytes > 0 ? (double)UsedPhysicalBytes / TotalPhysicalBytes * 100.0 : 0.0;
    public ulong CommittedBytes { get; init; }
    public ulong CommitLimitBytes { get; init; }
    public ulong CachedBytes { get; init; }
    public ulong PagedPoolBytes { get; init; }
    public ulong NonPagedPoolBytes { get; init; }
}
