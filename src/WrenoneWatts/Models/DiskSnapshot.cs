namespace WrenoneWatts.Models;

public record DriveDetail
{
    public string Name { get; init; } = string.Empty;
    public string VolumeLabel { get; init; } = string.Empty;
    public string DriveFormat { get; init; } = string.Empty;
    public ulong TotalSizeBytes { get; init; }
    public ulong FreeSpaceBytes { get; init; }
    public ulong UsedSpaceBytes => TotalSizeBytes > FreeSpaceBytes ? TotalSizeBytes - FreeSpaceBytes : 0;
    public double UsagePercent => TotalSizeBytes > 0 ? (double)UsedSpaceBytes / TotalSizeBytes * 100.0 : 0.0;
}

public record DiskSnapshot
{
    public double ActiveTimePercent { get; init; }
    public double ReadBytesPerSec { get; init; }
    public double WriteBytesPerSec { get; init; }
    public double TotalBytesPerSec => ReadBytesPerSec + WriteBytesPerSec;
    public double QueueLength { get; init; }
    public double ResponseTimeMs { get; init; }
    public IReadOnlyList<DriveDetail> Drives { get; init; } = Array.Empty<DriveDetail>();
}
