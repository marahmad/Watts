namespace WrenoneWatts.Models;

public record SystemSnapshot
{
    public DateTime Timestamp { get; init; } = DateTime.UtcNow;
    public CpuSnapshot Cpu { get; init; } = new();
    public MemorySnapshot Memory { get; init; } = new();
    public GpuSnapshot Gpu { get; init; } = new();
    public DiskSnapshot Disk { get; init; } = new();
    public NetworkSnapshot Network { get; init; } = new();
    public ProcessSnapshot Processes { get; init; } = new();
    public BatterySnapshot Battery { get; init; } = new();
    public PowerSnapshot Power { get; init; } = new();
}
