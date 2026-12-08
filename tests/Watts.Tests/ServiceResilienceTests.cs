using Microsoft.Extensions.Logging.Abstractions;
using Watts.Services;
using Watts.Services.Interfaces;
using Xunit;

namespace Watts.Tests;

public class ServiceResilienceTests
{
    [Fact]
    public void CpuService_LiveSnapshotAndIdempotentDispose_DoNotThrow()
    {
        var bridge = new NullHardwareBridge();
        var svc = new CpuService(NullLogger<CpuService>.Instance, bridge);

        var snap = svc.GetSnapshot();
        Assert.NotNull(snap);
        Assert.True(double.IsFinite(snap.TotalUsagePercent));
        Assert.InRange(snap.TotalUsagePercent, 0.0, 100.0);

        svc.Dispose();
        svc.Dispose();

        var afterDispose = svc.GetSnapshot();
        Assert.NotNull(afterDispose);
    }

    [Fact]
    public void GpuService_LiveSnapshotAndIdempotentDispose_DoNotThrow()
    {
        var bridge = new NullHardwareBridge();
        var svc = new GpuService(NullLogger<GpuService>.Instance, bridge);

        var snap = svc.GetSnapshot();
        Assert.NotNull(snap);
        Assert.True(double.IsFinite(snap.UtilizationPercent));
        Assert.InRange(snap.UtilizationPercent, 0.0, 100.0);

        svc.Dispose();
        svc.Dispose();

        var afterDispose = svc.GetSnapshot();
        Assert.NotNull(afterDispose);
    }

    [Fact]
    public void MemoryService_LiveSnapshotAndIdempotentDispose_DoNotThrow()
    {
        var svc = new MemoryService(NullLogger<MemoryService>.Instance);

        var snap = svc.GetSnapshot();
        Assert.NotNull(snap);
        Assert.True(snap.TotalPhysicalBytes > 0);
        Assert.True(snap.AvailablePhysicalBytes <= snap.TotalPhysicalBytes);

        svc.Dispose();
        svc.Dispose();
    }

    [Fact]
    public void DiskService_LiveSnapshotAndIdempotentDispose_DoNotThrow()
    {
        var svc = new DiskService(NullLogger<DiskService>.Instance);

        var snap = svc.GetSnapshot();
        Assert.NotNull(snap);
        Assert.True(double.IsFinite(snap.ReadBytesPerSec) && snap.ReadBytesPerSec >= 0.0);
        Assert.True(double.IsFinite(snap.WriteBytesPerSec) && snap.WriteBytesPerSec >= 0.0);
        Assert.True(double.IsFinite(snap.ActiveTimePercent) && snap.ActiveTimePercent >= 0.0);

        svc.Dispose();
        svc.Dispose();

        var afterDispose = svc.GetSnapshot();
        Assert.NotNull(afterDispose);
        Assert.Equal(0.0, afterDispose.ReadBytesPerSec);
    }

    [Fact]
    public void NetworkService_LiveSnapshotAndIdempotentDispose_DoNotThrow()
    {
        var svc = new NetworkService(NullLogger<NetworkService>.Instance);

        var snap = svc.GetSnapshot();
        Assert.NotNull(snap);
        Assert.True(double.IsFinite(snap.TotalBytesReceivedPerSec) && snap.TotalBytesReceivedPerSec >= 0.0);
        Assert.True(double.IsFinite(snap.TotalBytesSentPerSec) && snap.TotalBytesSentPerSec >= 0.0);
        Assert.All(snap.Adapters, adapter =>
            Assert.False(NetworkService.IsFilterOrShimAdapter(adapter.Name, adapter.Description),
                $"Filter/shim adapter '{adapter.Name}' ({adapter.Description}) should be excluded."));

        svc.Dispose();
        svc.Dispose();

        var afterDispose = svc.GetSnapshot();
        Assert.NotNull(afterDispose);
        Assert.Equal(0.0, afterDispose.TotalBytesReceivedPerSec);
    }

    [Theory]
    [InlineData("Ethernet-WFP Native MAC Layer LightWeight Filter-0000", "Realtek PCIe GbE Family Controller-WFP Native MAC Layer LightWeight Filter-0000", true)]
    [InlineData("Ethernet-QoS Packet Scheduler-0000", "Realtek PCIe GbE Family Controller-QoS Packet Scheduler-0000", true)]
    [InlineData("Ethernet-WFP 802.3 MAC Layer LightWeight Filter-0000", "Realtek PCIe GbE Family Controller-WFP 802.3 MAC Layer LightWeight Filter-0000", true)]
    [InlineData("Ethernet-Npcap Packet Driver (NPCAP)-0000", "Realtek PCIe GbE Family Controller-Npcap Packet Driver (NPCAP)-0000", true)]
    [InlineData("Ethernet", "Realtek PCIe GbE Family Controller", false)]
    [InlineData("Wi-Fi", "Intel(R) Wi-Fi 6 AX200 160MHz", false)]
    [InlineData("Tailscale", "Tailscale Tunnel", false)]
    [InlineData("wg0", "WireGuard Tunnel", false)]
    public void NetworkService_IsFilterOrShimAdapter_ExcludesOnlyNdisFilterShims(string name, string description, bool expectedFiltered)
    {
        Assert.Equal(expectedFiltered, NetworkService.IsFilterOrShimAdapter(name, description));
    }

    [Fact]
    public void ProcessService_LiveSnapshotAndIdempotentDispose_DoNotThrow()
    {
        var svc = new ProcessService(NullLogger<ProcessService>.Instance);

        var snap = svc.GetSnapshot();
        Assert.NotNull(snap);
        Assert.True(snap.TotalProcessCount > 0);
        Assert.NotEmpty(snap.AllProcesses);

        svc.Dispose();
        svc.Dispose();

        var afterDispose = svc.GetSnapshot();
        Assert.NotNull(afterDispose);
        Assert.Empty(afterDispose.AllProcesses);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(4)]
    [InlineData(-1)]
    public void ProcessService_KillProcess_RejectsProtectedSystemPids(int protectedPid)
    {
        using var svc = new ProcessService(NullLogger<ProcessService>.Instance);

        bool result = svc.KillProcess(protectedPid, out string errorMessage);

        Assert.False(result);
        Assert.False(string.IsNullOrWhiteSpace(errorMessage));
    }

    [Fact]
    public void ProcessService_KillProcess_RejectsSelfPid()
    {
        using var svc = new ProcessService(NullLogger<ProcessService>.Instance);

        bool result = svc.KillProcess(Environment.ProcessId, out string errorMessage);

        Assert.False(result);
        Assert.Contains("Watts", errorMessage, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("Wrenone", errorMessage, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void HardwareMonitorBridge_UpdateAndIdempotentDispose_DoNotThrow()
    {
        var bridge = new HardwareMonitorBridge(NullLogger<HardwareMonitorBridge>.Instance);

        bridge.Update();
        _ = bridge.GetCpuTemperature();
        _ = bridge.GetGpuTemperature();
        _ = bridge.GetCpuPowerWatts();
        _ = bridge.GetGpuPowerWatts();

        bridge.Dispose();
        bridge.Dispose();

        // Post-dispose calls remain safe no-ops
        bridge.Update();
        Assert.Null(bridge.GetCpuPowerWatts());
    }

    private sealed class NullHardwareBridge : IHardwareMonitorBridge
    {
        public void Update() { }
        public double? GetCpuTemperature() => null;
        public double? GetGpuTemperature() => null;
        public double? GetCpuCoreClock() => null;
        public double? GetGpuCoreClock() => null;
        public double? GetGpuMemoryClock() => null;
        public double? GetGpuFanSpeed() => null;
        public double? GetGpuPowerWatts() => null;
        public double? GetCpuPowerWatts() => null;
        public (ulong? usedBytes, ulong? totalBytes) GetGpuVramBytes() => (null, null);
        public double? GetMotherboardPowerWatts() => null;
        public double? GetMemoryPowerWatts() => null;
        public void Dispose() { }
    }
}
