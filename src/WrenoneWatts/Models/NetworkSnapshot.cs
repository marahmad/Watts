namespace WrenoneWatts.Models;

public record NetworkAdapterDetail
{
    public string Id { get; init; } = string.Empty;
    public string Name { get; init; } = string.Empty;
    public string Description { get; init; } = string.Empty;
    public string InterfaceType { get; init; } = string.Empty;
    public long SpeedBitsPerSec { get; init; }
    public double BytesReceivedPerSec { get; init; }
    public double BytesSentPerSec { get; init; }
    public ulong TotalBytesReceived { get; init; }
    public ulong TotalBytesSent { get; init; }
    public bool IsOperational { get; init; }
    public string Ipv4Address { get; init; } = string.Empty;
}

public record NetworkSnapshot
{
    public double TotalBytesReceivedPerSec { get; init; }
    public double TotalBytesSentPerSec { get; init; }
    public double TotalThroughputBytesPerSec => TotalBytesReceivedPerSec + TotalBytesSentPerSec;
    public IReadOnlyList<NetworkAdapterDetail> Adapters { get; init; } = Array.Empty<NetworkAdapterDetail>();
}
